using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

// What OBS Studio's own window (the "frontend") uses to manage scenes, sources, filters, transitions and the scene
// collection file. Signatures are from the libobs 32.2.2 headers (obs.h, obs-data.h, obs-properties.h).
internal static unsafe partial class Obs
{
    // --- Sources -------------------------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial ObsMonitoringType obs_source_get_monitoring_type(nint source);

    [LibraryImport(Library)]
    internal static partial uint obs_source_get_audio_mixers(nint source);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_enabled(nint source);

    /// <summary>Replaces every setting (unlike <see cref="obs_source_update"/>, which merges).</summary>
    [LibraryImport(Library)]
    internal static partial void obs_source_reset_settings(nint source, nint settings);

    /// <summary>Tells property views the source's properties changed (after a settings change).</summary>
    [LibraryImport(Library)]
    internal static partial void obs_source_update_properties(nint source);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_is_scene(nint source);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_is_group(nint source);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_removed(nint source);

    /// <summary>True while the source is shown on the program output (what viewers see).</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_active(nint source);

    /// <summary>True while the source is drawn anywhere (program, preview or a projector).</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_source_showing(nint source);

    // --- Filters -------------------------------------------------------------------------------------------

    /// <summary>The source a filter is attached to (borrowed), or null.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_filter_get_parent(nint filter);

    /// <summary>Returns a new reference, or null.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_source_get_filter_by_name(nint source, string name);

    [LibraryImport(Library)]
    internal static partial nuint obs_source_filter_count(nint source);

    /// <summary>The filter's position, 0 being the first applied; -1 if it isn't on the source.</summary>
    [LibraryImport(Library)]
    internal static partial int obs_source_filter_get_index(nint source, nint filter);

    [LibraryImport(Library)]
    internal static partial void obs_source_filter_set_index(nint source, nint filter, nuint index);

    /// <summary>The <paramref name="idx"/>th registered filter type; the id belongs to libobs.</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_enum_filter_types(nuint idx, nint* id);

    // --- Scenes and scene items ----------------------------------------------------------------------------

    /// <summary>Returns a new scene reference, or null if the scene is being destroyed.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_scene_get_ref(nint scene);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_scene_is_group(nint scene);

    /// <summary>The group's scene (borrowed), or null if the source isn't a group.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_group_from_source(nint source);

    /// <summary>
    /// Runs <paramref name="func"/> (<c>void (*)(void *data, obs_scene_t *scene)</c>) with the scene locked, so
    /// an item can be added and set up before the scene renders it.
    /// </summary>
    [LibraryImport(Library)]
    internal static partial void obs_scene_atomic_update(nint scene, delegate* unmanaged<nint, nint, void> func, nint data);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_addref(nint item);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_release(nint item);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_sceneitem_locked(nint item);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_sceneitem_is_group(nint item);

    [LibraryImport(Library)]
    internal static partial ObsBlendingType obs_sceneitem_get_blending_mode(nint item);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_set_blending_mode(nint item, ObsBlendingType type);

    [LibraryImport(Library)]
    internal static partial ObsScaleType obs_sceneitem_get_scale_filter(nint item);

    [LibraryImport(Library)]
    internal static partial void obs_sceneitem_set_scale_filter(nint item, ObsScaleType filter);

    // --- Transitions ---------------------------------------------------------------------------------------

    /// <summary>Shows <paramref name="source"/> at once, with no transition.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_transition_set(nint transition, nint source);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_transition_start(nint transition, ObsTransitionMode mode, uint duration_ms, nint dest);

    [LibraryImport(Library)]
    internal static partial void obs_transition_set_size(nint transition, uint cx, uint cy);

    /// <summary>Returns a new reference to the source the transition is showing (or moving to), or null.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_transition_get_active_source(nint transition);

    // --- Saving and loading --------------------------------------------------------------------------------

    /// <summary>
    /// Returns a new array with every saved (non-private) source for which <paramref name="callback"/>
    /// (<c>bool (*)(void *data, obs_source_t *source)</c>) returns true.
    /// </summary>
    [LibraryImport(Library)]
    internal static partial nint obs_save_sources_filtered(delegate* unmanaged<nint, nint, byte> callback, nint data);

    // --- Global state --------------------------------------------------------------------------------------

    /// <summary>libobs' own signal handler: source_create, source_remove, source_rename, ... (obs.c obs_signals).</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_get_signal_handler();

    /// <summary>True while any output (streaming, recording, ...) is using video.</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_video_active();

    // --- Data ----------------------------------------------------------------------------------------------

    /// <summary>JSON including default values; belongs to the data object and is valid until the next call.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_data_get_json_with_defaults(nint data);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_data_save_json_pretty_safe(nint data, string file, string temp_ext, string? backup_ext);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_data_has_user_value(nint data, string name);

    [LibraryImport(Library)]
    internal static partial void obs_data_array_push_back_array(nint array, nint array2);

    // --- Properties ----------------------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial double obs_property_list_item_float(nint property, nuint idx);
}
