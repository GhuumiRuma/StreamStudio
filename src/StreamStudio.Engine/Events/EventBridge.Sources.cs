using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Events;

/// <summary>Sources, inputs and filters (obs-websocket's EventHandler_Inputs, _Scenes and _Filters).</summary>
internal sealed unsafe partial class EventBridge
{
    // --- Global signals ---------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void OnSourceCreate(nint data, nint cd) => Run("source_create", cd, static (b, c) => b.SourceCreated(c));

    [UnmanagedCallersOnly]
    private static void OnSourceRemove(nint data, nint cd) => Run("source_remove", cd, static (b, c) => b.SourceRemoved(c));

    [UnmanagedCallersOnly]
    private static void OnSourceDestroy(nint data, nint cd) => Run("source_destroy", cd, static (b, c) => b.SourceDestroyed(c));

    [UnmanagedCallersOnly]
    private static void OnSourceRename(nint data, nint cd) => Run("source_rename", cd, static (b, c) => b.SourceRenamed(c));

    [UnmanagedCallersOnly]
    private static void OnSourceUpdate(nint data, nint cd) => Run("source_update", cd, static (b, c) => b.SourceUpdated(c));

    private void SourceCreated(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source == 0)
        {
            return;
        }

        var type = Obs.obs_source_get_type(source);
        if (type is not (ObsSourceType.Input or ObsSourceType.Scene))
        {
            return;
        }

        Connect(source, type);
        if (type == ObsSourceType.Scene)
        {
            Send("SceneCreated", Data("SceneCreated", () => SceneEntry(source)), dirty: true);
            return;
        }

        var payload = Data("InputCreated", () => ObsObjects.InputCreated(source));
        Dispatch(source, input =>
        {
            _events.MarkDirty();
            if (payload is not null && _events.Wants("InputCreated"))
            {
                _events.Emit("InputCreated", payload);
            }

            _events.InputCreated(input);
        });
    }

    private void SourceRemoved(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source != 0)
        {
            SendRemoved(source, Obs.obs_source_get_type(source));
        }
    }

    private void SourceDestroyed(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source == 0)
        {
            return;
        }

        var type = Obs.obs_source_get_type(source);
        if (type is not (ObsSourceType.Input or ObsSourceType.Scene))
        {
            return;
        }

        Disconnect(source, type);

        // Removed sources were reported by source_remove; this catches inputs freed with their last scene item.
        if (!Obs.obs_source_removed(source))
        {
            SendRemoved(source, type);
        }
    }

    private void SendRemoved(nint source, ObsSourceType type)
    {
        switch (type)
        {
            case ObsSourceType.Input:
                var name = ObsObjects.Name(source);
                var payload = Data("InputRemoved", () => new JsonObject
                {
                    ["inputName"] = name,
                    ["inputUuid"] = ObsObjects.Uuid(source),
                });
                Dispatch(() =>
                {
                    _events.MarkDirty();
                    if (payload is not null && _events.Wants("InputRemoved"))
                    {
                        _events.Emit("InputRemoved", payload);
                    }

                    _events.InputRemoved(name);
                });
                break;
            case ObsSourceType.Scene:
                Send("SceneRemoved", Data("SceneRemoved", () => SceneEntry(source)), dirty: true);
                break;
        }
    }

    private void SourceRenamed(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source == 0)
        {
            return;
        }

        var newName = Obs.CalldataString(cd, "new_name") ?? ObsObjects.Name(source);
        var oldName = Obs.CalldataString(cd, "prev_name") ?? string.Empty;
        switch (Obs.obs_source_get_type(source))
        {
            case ObsSourceType.Input:
                Send("InputNameChanged", Data("InputNameChanged", () => new JsonObject
                {
                    ["inputUuid"] = ObsObjects.Uuid(source),
                    ["oldInputName"] = oldName,
                    ["inputName"] = newName,
                }), dirty: true);
                break;
            case ObsSourceType.Scene:
                var payload = Data("SceneNameChanged", () => new JsonObject
                {
                    ["sceneUuid"] = ObsObjects.Uuid(source),
                    ["oldSceneName"] = oldName,
                    ["sceneName"] = newName,
                });
                Dispatch(() =>
                {
                    _events.MarkDirty();
                    if (payload is not null && _events.Wants("SceneNameChanged"))
                    {
                        _events.Emit("SceneNameChanged", payload);
                    }

                    _events.SceneRenamed();
                });
                break;
        }
    }

    /// <summary>An input's settings changed (for video sources this arrives on the graphics thread).</summary>
    private void SourceUpdated(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source == 0 || Obs.obs_source_get_type(source) != ObsSourceType.Input)
        {
            return;
        }

        Dispatch(source, input =>
        {
            _events.MarkDirty();
            if (_events.Wants("InputSettingsChanged"))
            {
                _events.Emit("InputSettingsChanged", new JsonObject
                {
                    ["inputName"] = ObsObjects.Name(input),
                    ["inputUuid"] = ObsObjects.Uuid(input),
                    ["inputSettings"] = ObsJson.SourceSettings(input),
                });
            }
        });
    }

    private static JsonObject SceneEntry(nint scene) => new()
    {
        ["sceneName"] = ObsObjects.Name(scene),
        ["sceneUuid"] = ObsObjects.Uuid(scene),
        ["isGroup"] = Obs.obs_source_is_group(scene),
    };

    private static JsonObject InputEntry(nint input) => new()
    {
        ["inputName"] = ObsObjects.Name(input),
        ["inputUuid"] = ObsObjects.Uuid(input),
    };

    // --- Input signals ----------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void OnMute(nint data, nint cd) => Run("mute", cd, static (b, c) => b.MuteChanged(c));

    [UnmanagedCallersOnly]
    private static void OnVolume(nint data, nint cd) => Run("volume", cd, static (b, c) => b.VolumeChanged(c));

    [UnmanagedCallersOnly]
    private static void OnAudioMonitoring(nint data, nint cd) => Run("audio_monitoring", cd, static (b, c) => b.MonitoringChanged(c));

    private void MuteChanged(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source == 0)
        {
            return;
        }

        var muted = Obs.CalldataBool(cd, "muted");
        Send("InputMuteStateChanged", Data("InputMuteStateChanged", () =>
        {
            var entry = InputEntry(source);
            entry["inputMuted"] = muted;
            return entry;
        }), dirty: true);
    }

    /// <summary>The new volume comes from the signal: libobs applies it after signalling.</summary>
    private void VolumeChanged(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source == 0)
        {
            return;
        }

        var (mul, db) = ObsObjects.Volume((float)Obs.CalldataDouble(cd, "volume"));
        Send("InputVolumeChanged", Data("InputVolumeChanged", () =>
        {
            var entry = InputEntry(source);
            entry["inputVolumeMul"] = mul;
            entry["inputVolumeDb"] = db;
            return entry;
        }), dirty: true);
    }

    private void MonitoringChanged(nint cd)
    {
        var source = Obs.CalldataPointer(cd, "source");
        if (source == 0)
        {
            return;
        }

        var type = (ObsMonitoringType)Obs.CalldataInt(cd, "type");
        Send("InputAudioMonitorTypeChanged", Data("InputAudioMonitorTypeChanged", () =>
        {
            var entry = InputEntry(source);
            entry["monitorType"] = ObsNames.Monitoring(type);
            return entry;
        }), dirty: true);
    }

    // --- Filter list signals (on inputs and scenes) -----------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void OnFilterAdd(nint data, nint cd) => Run("filter_add", cd, static (b, c) => b.FilterAdded(c));

    [UnmanagedCallersOnly]
    private static void OnFilterRemove(nint data, nint cd) => Run("filter_remove", cd, static (b, c) => b.FilterRemoved(c));

    [UnmanagedCallersOnly]
    private static void OnReorderFilters(nint data, nint cd) => Run("reorder_filters", cd, static (b, c) => b.FiltersReordered(c));

    private void FilterAdded(nint cd)
    {
        var parent = Obs.CalldataPointer(cd, "source");
        var filter = Obs.CalldataPointer(cd, "filter");
        if (parent == 0 || filter == 0)
        {
            return;
        }

        Connect(filter, ObsSourceType.Filter);
        Send("SourceFilterCreated", Data("SourceFilterCreated", () =>
        {
            var kind = ObsObjects.Kind(filter);
            return new JsonObject
            {
                ["sourceName"] = ObsObjects.Name(parent),
                ["filterName"] = ObsObjects.Name(filter),
                ["filterKind"] = kind,
                ["filterIndex"] = FilterIndex(parent, filter),
                ["filterSettings"] = ObsJson.SourceSettings(filter),
                ["defaultFilterSettings"] = ObsJson.DefaultSettings(kind),
            };
        }), dirty: true);
    }

    private void FilterRemoved(nint cd)
    {
        var parent = Obs.CalldataPointer(cd, "source");
        var filter = Obs.CalldataPointer(cd, "filter");
        if (parent == 0 || filter == 0)
        {
            return;
        }

        Disconnect(filter, ObsSourceType.Filter);
        Send("SourceFilterRemoved", Data("SourceFilterRemoved", () => new JsonObject
        {
            ["sourceName"] = ObsObjects.Name(parent),
            ["filterName"] = ObsObjects.Name(filter),
        }), dirty: true);
    }

    private void FiltersReordered(nint cd)
    {
        var parent = Obs.CalldataPointer(cd, "source");
        if (parent == 0)
        {
            return;
        }

        Send("SourceFilterListReindexed", Data("SourceFilterListReindexed", () => new JsonObject
        {
            ["sourceName"] = ObsObjects.Name(parent),
            ["filters"] = ObsObjects.Filters(parent),
        }), dirty: true);
    }

    /// <summary>A filter's position in the order filters are applied (obs-websocket's GetSourceFilterIndex).</summary>
    private static int FilterIndex(nint parent, nint filter)
    {
        var filters = ObsEnum.Filters(parent);
        try
        {
            return filters.FindIndex(f => f.Handle == filter);
        }
        finally
        {
            ObsEnum.DisposeAll(filters);
        }
    }

    // --- Each filter's own signals ----------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void OnFilterEnable(nint data, nint cd) => Run("enable", cd, static (b, c) => b.FilterEnabled(c));

    [UnmanagedCallersOnly]
    private static void OnFilterRename(nint data, nint cd) => Run("rename", cd, static (b, c) => b.FilterRenamed(c));

    [UnmanagedCallersOnly]
    private static void OnFilterUpdate(nint data, nint cd) => Run("update", cd, static (b, c) => b.FilterUpdated(c));

    private void FilterEnabled(nint cd)
    {
        var filter = Obs.CalldataPointer(cd, "source");
        var parent = filter == 0 ? 0 : Obs.obs_filter_get_parent(filter);
        if (parent == 0)
        {
            return;
        }

        var enabled = Obs.CalldataBool(cd, "enabled");
        Send("SourceFilterEnableStateChanged", Data("SourceFilterEnableStateChanged", () => new JsonObject
        {
            ["sourceName"] = ObsObjects.Name(parent),
            ["filterName"] = ObsObjects.Name(filter),
            ["filterEnabled"] = enabled,
        }), dirty: true);
    }

    private void FilterRenamed(nint cd)
    {
        var filter = Obs.CalldataPointer(cd, "source");
        var parent = filter == 0 ? 0 : Obs.obs_filter_get_parent(filter);
        if (parent == 0)
        {
            return;
        }

        var newName = Obs.CalldataString(cd, "new_name") ?? ObsObjects.Name(filter);
        var oldName = Obs.CalldataString(cd, "prev_name") ?? string.Empty;
        Send("SourceFilterNameChanged", Data("SourceFilterNameChanged", () => new JsonObject
        {
            ["sourceName"] = ObsObjects.Name(parent),
            ["oldFilterName"] = oldName,
            ["filterName"] = newName,
        }), dirty: true);
    }

    /// <summary>A filter's settings changed (for video filters this arrives on the graphics thread).</summary>
    private void FilterUpdated(nint cd)
    {
        var filter = Obs.CalldataPointer(cd, "source");
        if (filter == 0)
        {
            return;
        }

        Dispatch(filter, f =>
        {
            var parent = Obs.obs_filter_get_parent(f);
            if (parent == 0)
            {
                return;
            }

            _events.MarkDirty();
            if (_events.Wants("SourceFilterSettingsChanged"))
            {
                _events.Emit("SourceFilterSettingsChanged", new JsonObject
                {
                    ["sourceName"] = ObsObjects.Name(parent),
                    ["filterName"] = ObsObjects.Name(f),
                    ["filterSettings"] = ObsJson.SourceSettings(f),
                });
            }
        });
    }
}
