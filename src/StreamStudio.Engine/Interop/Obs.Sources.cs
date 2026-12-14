using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

internal static unsafe partial class Obs
{
    // --- Sources -------------------------------------------------------------------------------------------

    /// <summary>Returns a new reference (named, listed with the user's sources).</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_source_create(string id, string name, nint settings, nint hotkey_data);

    /// <summary>Returns a new reference to a source that is not listed or saved with the user's sources.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_source_create_private(string id, string? name, nint settings);

    [LibraryImport(Library)]
    internal static partial void obs_source_release(nint source);

    /// <summary>Returns a new reference, or null if the source is being destroyed.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_source_get_ref(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_remove(nint source);

    /// <summary>Runs the source's load callback with its current settings (a scene reads <c>custom_size</c> here).</summary>
    [LibraryImport(Library)]
    internal static partial void obs_source_load(nint source);

    /// <summary>Returns a new weak reference (keeps the pointer valid, not the source alive).</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_source_get_weak_source(nint source);

    /// <summary>Returns a new reference, or null once the source is gone.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_weak_source_get_source(nint weak);

    [LibraryImport(Library)]
    internal static partial void obs_weak_source_release(nint weak);

    /// <summary>True once the source behind a weak reference has been destroyed (or is being destroyed).</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_weak_source_expired(nint weak);

    /// <summary>Returns a new reference, or null.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_get_source_by_uuid(string uuid);

    /// <summary>Returns a new reference, or null.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_get_source_by_name(string name);

    [LibraryImport(Library)]
    internal static partial nint obs_source_get_name(nint source);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_source_set_name(nint source, string name);

    [LibraryImport(Library)]
    internal static partial nint obs_source_get_id(nint source);

    [LibraryImport(Library)]
    internal static partial nint obs_source_get_unversioned_id(nint source);

    [LibraryImport(Library)]
    internal static partial nint obs_source_get_uuid(nint source);

    [LibraryImport(Library)]
    internal static partial ObsSourceType obs_source_get_type(nint source);

    [LibraryImport(Library)]
    internal static partial uint obs_source_get_output_flags(nint source);

    /// <summary>How far the source's sound is moved later (positive) or sooner, in nanoseconds.</summary>
    [LibraryImport(Library)]
    internal static partial long obs_source_get_sync_offset(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_set_sync_offset(nint source, long offset);

    [LibraryImport(Library)]
    internal static partial uint obs_source_get_width(nint source);

    [LibraryImport(Library)]
    internal static partial uint obs_source_get_height(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_update(nint source, nint settings);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_source_get_settings(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_video_render(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_inc_showing(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_dec_showing(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_set_enabled(nint source, [MarshalAs(UnmanagedType.U1)] bool enabled);

    [LibraryImport(Library)]
    internal static partial void obs_source_set_hidden(nint source, [MarshalAs(UnmanagedType.U1)] bool hidden);

    [LibraryImport(Library)]
    internal static partial void obs_source_set_volume(nint source, float volume);

    [LibraryImport(Library)]
    internal static partial float obs_source_get_volume(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_set_muted(nint source, [MarshalAs(UnmanagedType.U1)] bool muted);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_muted(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_set_monitoring_type(nint source, ObsMonitoringType type);

    [LibraryImport(Library)]
    internal static partial void obs_source_set_audio_mixers(nint source, uint mixers);

    [LibraryImport(Library)]
    internal static partial nint obs_source_get_signal_handler(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_source_filter_add(nint source, nint filter);

    [LibraryImport(Library)]
    internal static partial void obs_source_filter_remove(nint source, nint filter);

    /// <summary>Callback: <c>void (*)(obs_source_t *parent, obs_source_t *child, void *param)</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_source_enum_filters(nint source, delegate* unmanaged<nint, nint, nint, void> callback, nint param);

    // --- Custom filter types -------------------------------------------------------------------------------

    /// <summary>libobs copies <paramref name="size"/> bytes of the info; the strings and callbacks must outlive the process.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_register_source_s(ObsSourceInfo* info, nuint size);

    /// <summary>What a filter draws: the next filter down, or the source itself (borrowed).</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_filter_get_target(nint filter);

    /// <summary>The source's size before any filter that changes it (so its real picture size).</summary>
    [LibraryImport(Library)]
    internal static partial uint obs_source_get_base_width(nint source);

    [LibraryImport(Library)]
    internal static partial uint obs_source_get_base_height(nint source);

    /// <summary>
    /// Starts a filter's draw: what the filter draws on is rendered into a texture the effect can sample. Returns
    /// false when the filter should draw nothing (it has already passed the picture through).
    /// </summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_process_filter_begin(nint filter, GsColorFormat format, ObsAllowDirectRender allowDirectRender);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_source_process_filter_tech_end(nint filter, nint effect, uint width, uint height, string tech_name);

    /// <summary>Draws the picture unchanged (a filter calls this when it has nothing to do).</summary>
    [LibraryImport(Library)]
    internal static partial void obs_source_skip_video_filter(nint filter);

    /// <summary>Callback: <c>bool (*)(void *param, obs_source_t *source)</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_enum_sources(delegate* unmanaged<nint, nint, byte> callback, nint param);

    /// <summary>Callback: <c>bool (*)(void *param, obs_source_t *source)</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_enum_scenes(delegate* unmanaged<nint, nint, byte> callback, nint param);

    // --- Saving and loading --------------------------------------------------------------------------------

    /// <summary>Returns a new array reference with every saved (non-private) source.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_save_sources();

    /// <summary>Callback: <c>void (*)(void *private_data, obs_source_t *source)</c>, called for each loaded source.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_load_sources(nint array, delegate* unmanaged<nint, nint, void> callback, nint private_data);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_save_source(nint source);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_load_source(nint data);

    // --- Scenes and scene items ----------------------------------------------------------------------------

    /// <summary>Returns a new scene reference (release with <see cref="obs_scene_release"/>).</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_scene_create(string name);

    [LibraryImport(Library)]
    internal static partial void obs_scene_release(nint scene);

    /// <summary>Borrowed: the scene's own source.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_scene_get_source(nint scene);

    /// <summary>Borrowed; null if the source is not a scene.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_scene_from_source(nint source);

    /// <summary>Borrowed: the scene owns the new item.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_scene_add(nint scene, nint source);

    /// <summary>Callback: <c>bool (*)(obs_scene_t *scene, obs_sceneitem_t *item, void *param)</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_scene_enum_items(nint scene, delegate* unmanaged<nint, nint, nint, byte> callback, nint param);

    [LibraryImport(Library)]
    internal static partial nint obs_scene_find_sceneitem_by_id(nint scene, long id);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_scene_find_source(nint scene, string name);

    [LibraryImport(Library)]
    internal static partial long obs_sceneitem_get_id(nint item);

    /// <summary>Borrowed.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_sceneitem_get_source(nint item);

    /// <summary>Borrowed.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_sceneitem_get_scene(nint item);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_remove(nint item);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_sceneitem_set_visible(nint item, [MarshalAs(UnmanagedType.U1)] bool visible);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_sceneitem_visible(nint item);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_sceneitem_set_locked(nint item, [MarshalAs(UnmanagedType.U1)] bool locked);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_get_info2(nint item, ObsTransformInfo* info);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_set_info2(nint item, ObsTransformInfo* info);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_get_crop(nint item, ObsSceneItemCrop* crop);

    /// <summary>Returns a new reference to the item's private settings, which libobs saves with the item.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_sceneitem_get_private_settings(nint item);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_set_crop(nint item, ObsSceneItemCrop* crop);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_set_order(nint item, ObsOrderMovement movement);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_set_order_position(nint item, int position);

    [LibraryImport(Library)]
    internal static partial int obs_sceneitem_get_order_position(nint item);

    // --- Audio monitoring (headphones) and level meters ----------------------------------------------------

    /// <summary>Callback: <c>bool (*)(void *data, const char *name, const char *id)</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_enum_audio_monitoring_devices(delegate* unmanaged<nint, byte*, byte*, byte> callback, nint data);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_set_audio_monitoring_device(string name, string id);

    [LibraryImport(Library)]
    internal static partial void obs_get_audio_monitoring_device(nint* name, nint* id);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_audio_monitoring_available();

    [LibraryImport(Library)]
    internal static partial nint obs_volmeter_create(ObsFaderType type);

    [LibraryImport(Library)]
    internal static partial void obs_volmeter_destroy(nint volmeter);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_volmeter_attach_source(nint volmeter, nint source);

    [LibraryImport(Library)]
    internal static partial void obs_volmeter_detach_source(nint volmeter);

    [LibraryImport(Library)]
    internal static partial void obs_volmeter_set_peak_meter_type(nint volmeter, ObsPeakMeterType type);

    [LibraryImport(Library)]
    internal static partial int obs_volmeter_get_nr_channels(nint volmeter);

    /// <summary>Callback: <c>void (*)(void *param, const float magnitude[8], const float peak[8], const float input_peak[8])</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_volmeter_add_callback(nint volmeter, delegate* unmanaged<nint, float*, float*, float*, void> callback, nint param);

    [LibraryImport(Library)]
    internal static partial void obs_volmeter_remove_callback(nint volmeter, delegate* unmanaged<nint, float*, float*, float*, void> callback, nint param);
}
