using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

internal static unsafe partial class Obs
{
    // --- Encoders ------------------------------------------------------------------------------------------

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_video_encoder_create(string id, string name, nint settings, nint hotkey_data);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_audio_encoder_create(string id, string name, nint settings, nuint mixer_idx, nint hotkey_data);

    [LibraryImport(Library)]
    internal static partial void obs_encoder_release(nint encoder);

    [LibraryImport(Library)]
    internal static partial void obs_encoder_set_video(nint encoder, nint video);

    [LibraryImport(Library)]
    internal static partial void obs_encoder_set_audio(nint encoder, nint audio);

    [LibraryImport(Library)]
    internal static partial void obs_encoder_update(nint encoder, nint settings);

    [LibraryImport(Library)]
    internal static partial nint obs_encoder_get_id(nint encoder);

    [LibraryImport(Library)]
    internal static partial nint obs_encoder_get_codec(nint encoder);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_encoder_active(nint encoder);

    /// <summary>Returns a new reference, or null if the encoder is being destroyed.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_encoder_get_ref(nint encoder);

    /// <summary>Encode every Nth frame of the mix. Only works before the encoder starts.</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_encoder_set_frame_rate_divisor(nint encoder, uint divisor);

    // --- Services ------------------------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial void obs_register_service_s(ObsServiceInfo* info, nuint size);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_service_create(string id, string name, nint settings, nint hotkey_data);

    [LibraryImport(Library)]
    internal static partial void obs_service_release(nint service);

    [LibraryImport(Library)]
    internal static partial void obs_service_update(nint service, nint settings);

    // --- Outputs -------------------------------------------------------------------------------------------

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_output_create(string id, string name, nint settings, nint hotkey_data);

    [LibraryImport(Library)]
    internal static partial void obs_output_release(nint output);

    [LibraryImport(Library)]
    internal static partial void obs_output_set_video_encoder(nint output, nint encoder);

    [LibraryImport(Library)]
    internal static partial void obs_output_set_audio_encoder(nint output, nint encoder, nuint idx);

    [LibraryImport(Library)]
    internal static partial void obs_output_set_service(nint output, nint service);

    [LibraryImport(Library)]
    internal static partial void obs_output_set_reconnect_settings(nint output, int retry_count, int retry_sec);

    [LibraryImport(Library)]
    internal static partial void obs_output_update(nint output, nint settings);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_output_start(nint output);

    [LibraryImport(Library)]
    internal static partial void obs_output_stop(nint output);

    [LibraryImport(Library)]
    internal static partial void obs_output_force_stop(nint output);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_output_active(nint output);

    /// <summary>Pauses or resumes an output that can pause (a recording); false when it can't.</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_output_pause(nint output, [MarshalAs(UnmanagedType.U1)] bool pause);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_output_paused(nint output);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_output_reconnecting(nint output);

    [LibraryImport(Library)]
    internal static partial nint obs_output_get_last_error(nint output);

    [LibraryImport(Library)]
    internal static partial int obs_output_get_frames_dropped(nint output);

    [LibraryImport(Library)]
    internal static partial int obs_output_get_total_frames(nint output);

    [LibraryImport(Library)]
    internal static partial ulong obs_output_get_total_bytes(nint output);

    [LibraryImport(Library)]
    internal static partial int obs_output_get_connect_time_ms(nint output);

    /// <summary>0 (no backlog) to 1 (the network can't keep up).</summary>
    [LibraryImport(Library)]
    internal static partial float obs_output_get_congestion(nint output);

    [LibraryImport(Library)]
    internal static partial nint obs_output_get_signal_handler(nint output);

    // --- Signals (callback/signal.h, callback/calldata.h) --------------------------------------------------

    /// <summary>Callback: <c>void (*)(void *data, calldata_t *cd)</c>; runs on the libobs thread that raised the signal.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void signal_handler_connect(nint handler, string signal, delegate* unmanaged<nint, nint, void> callback, nint data);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void signal_handler_disconnect(nint handler, string signal, delegate* unmanaged<nint, nint, void> callback, nint data);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool calldata_get_data(nint data, string name, void* output, nuint size);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool calldata_get_string(nint data, string name, nint* str);

    internal static long CalldataInt(nint calldata, string name)
    {
        long value = 0;
        return calldata_get_data(calldata, name, &value, sizeof(long)) ? value : 0;
    }

    internal static nint CalldataPointer(nint calldata, string name)
    {
        nint value = 0;
        return calldata_get_data(calldata, name, &value, (nuint)sizeof(nint)) ? value : 0;
    }

    /// <summary>A <c>float</c> parameter (calldata keeps floats as 8-byte doubles).</summary>
    internal static double CalldataDouble(nint calldata, string name)
    {
        double value = 0;
        return calldata_get_data(calldata, name, &value, sizeof(double)) ? value : 0;
    }

    /// <summary>A C <c>bool</c> parameter (one byte in calldata).</summary>
    internal static bool CalldataBool(nint calldata, string name)
    {
        byte value = 0;
        return calldata_get_data(calldata, name, &value, sizeof(byte)) && value != 0;
    }

    /// <summary>A <c>string</c> parameter, copied; null when missing.</summary>
    internal static string? CalldataString(nint calldata, string name)
    {
        nint value = 0;
        return calldata_get_string(calldata, name, &value) ? Utf8.ReadOrNull(value) : null;
    }
}
