using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

/// <summary>
/// Minimal P/Invoke bindings for libobs 32.2.2 (obs.dll from the pinned OBS Studio 32.2.2 runtime). Every
/// declaration was checked against the 32.2.2 headers; the struct layouts are pinned by tests.
/// </summary>
/// <remarks>
/// Conventions: handles are raw pointers; functions whose libobs documentation says they return a new reference
/// must be released by the caller. C <c>bool</c> parameters and results marshal as one byte. <c>const char*</c>
/// results are returned as pointers, never as strings (the marshaller would try to free them), and read with
/// <see cref="Utf8.Read(nint)"/>. Callbacks are <c>[UnmanagedCallersOnly]</c> function pointers.
/// </remarks>
internal static unsafe partial class Obs
{
    internal const string Library = "obs";

    /// <summary>LIBOBS_API_VER of the pinned runtime: (32 &lt;&lt; 24) | (2 &lt;&lt; 16) | 2.</summary>
    internal const uint ExpectedVersion = 0x20020002;
    internal const string ExpectedVersionString = "32.2.2";

    // --- Startup, shutdown, version ------------------------------------------------------------------------

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_startup(string locale, string? module_config_path, nint store);

    [LibraryImport(Library)]
    internal static partial void obs_shutdown();

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_initialized();

    [LibraryImport(Library)]
    internal static partial uint obs_get_version();

    [LibraryImport(Library)]
    internal static partial nint obs_get_version_string();

    [LibraryImport(Library)]
    internal static partial int obs_reset_video(ObsVideoInfo* ovi);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_reset_audio2(ObsAudioInfo2* oai);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_get_video_info(ObsVideoInfo* ovi);

    [LibraryImport(Library)]
    internal static partial void obs_apply_private_data(nint settings);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_get_private_data();

    [LibraryImport(Library)]
    internal static partial void obs_init_win32_crash_handler();

    // --- Modules -------------------------------------------------------------------------------------------

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int obs_open_module(nint* module, string path, string data_path);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_init_module(nint module);

    [LibraryImport(Library)]
    internal static partial void obs_log_loaded_modules();

    [LibraryImport(Library)]
    internal static partial void obs_post_load_modules();

    // --- Types ---------------------------------------------------------------------------------------------

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_enum_input_types2(nuint idx, nint* id, nint* unversioned_id);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_enum_encoder_types(nuint idx, nint* id);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_get_latest_input_type_id(string unversioned_id);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial uint obs_get_source_output_flags(string id);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_get_encoder_codec(string id);

    /// <summary>The translated display name of a source type (for example "Window Capture").</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_source_get_display_name(string id);

    // --- Output channels -----------------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial void obs_set_output_source(uint channel, nint source);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_get_output_source(uint channel);

    /// <summary>Waits for sources released on other threads to finish being destroyed; returns true if it had to wait.</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_wait_for_destroy_queue();

    // --- Tasks and threads ---------------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial void obs_queue_task(ObsTaskType type, delegate* unmanaged<nint, void> task, nint param, [MarshalAs(UnmanagedType.U1)] bool wait);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_in_task_thread(ObsTaskType type);

    [LibraryImport(Library)]
    internal static partial void obs_set_ui_task_handler(delegate* unmanaged<delegate* unmanaged<nint, void>, nint, byte, void> handler);

    [LibraryImport(Library)]
    internal static partial void obs_hotkey_enable_background_press([MarshalAs(UnmanagedType.U1)] bool enable);

    // --- Video stats ---------------------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial double obs_get_active_fps();

    [LibraryImport(Library)]
    internal static partial uint obs_get_lagged_frames();

    [LibraryImport(Library)]
    internal static partial uint obs_get_total_frames();

    [LibraryImport(Library)]
    internal static partial ulong obs_get_average_frame_time_ns();

    [LibraryImport(Library)]
    internal static partial ulong obs_get_frame_interval_ns();

    [LibraryImport(Library)]
    internal static partial ulong obs_get_video_frame_time();

    [LibraryImport(Library)]
    internal static partial nint obs_get_video();

    [LibraryImport(Library)]
    internal static partial nint obs_get_audio();

    [LibraryImport(Library)]
    internal static partial uint video_output_get_skipped_frames(nint video);

    [LibraryImport(Library)]
    internal static partial uint video_output_get_total_frames(nint video);

    // --- util/base.h, util/platform.h, util/bmem.h ---------------------------------------------------------

    /// <summary><c>void (*)(int lvl, const char *msg, va_list args, void *p)</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void base_set_log_handler(delegate* unmanaged<int, byte*, nint, nint, void> handler, nint param);

    /// <summary><c>void (*)(const char *format, va_list args, void *param)</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void base_set_crash_handler(delegate* unmanaged<byte*, nint, nint, void> handler, nint param);

    [LibraryImport(Library)]
    internal static partial void bfree(nint ptr);

    /// <summary>Number of libobs allocations still alive; logged after shutdown as a leak check.</summary>
    [LibraryImport(Library)]
    internal static partial int bnum_allocs();

    /// <summary>Returns memory to free with <see cref="bfree"/>.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint os_get_executable_path_ptr(string name);
}
