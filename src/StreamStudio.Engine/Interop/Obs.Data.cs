using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

internal static unsafe partial class Obs
{
    // --- obs_data_t (settings objects; reference counted) ---------------------------------------------------

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_data_create();

    /// <summary>Returns a new reference, or null if the JSON is invalid.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_data_create_from_json(string json_string);

    /// <summary>Returns a new reference, or null. Falls back to the backup file if the main file is unreadable.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_data_create_from_json_file_safe(string file, string backup_ext);

    /// <summary>Writes through a temp file and keeps the previous file as a backup.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_data_save_json_safe(nint data, string file, string temp_ext, string backup_ext);

    [LibraryImport(Library)]
    internal static partial void obs_data_release(nint data);

    /// <summary>Copies every value set in <paramref name="apply_data"/> into <paramref name="target"/>.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_data_apply(nint target, nint apply_data);

    /// <summary>The returned string belongs to the data object and is valid until the next call.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_data_get_json(nint data);

    [LibraryImport(Library)]
    internal static partial nint obs_data_get_json_pretty(nint data);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_erase(nint data, string name);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_string(nint data, string name, string? val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_int(nint data, string name, long val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_double(nint data, string name, double val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_bool(nint data, string name, [MarshalAs(UnmanagedType.U1)] bool val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_obj(nint data, string name, nint obj);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_array(nint data, string name, nint array);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_default_int(nint data, string name, long val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_default_double(nint data, string name, double val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_default_bool(nint data, string name, [MarshalAs(UnmanagedType.U1)] bool val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void obs_data_set_default_string(nint data, string name, string? val);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_data_get_string(nint data, string name);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial long obs_data_get_int(nint data, string name);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial double obs_data_get_double(nint data, string name);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_data_get_bool(nint data, string name);

    /// <summary>Returns a new reference, or null.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_data_get_obj(nint data, string name);

    /// <summary>Returns a new reference, or null.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_data_get_array(nint data, string name);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_data_array_create();

    [LibraryImport(Library)]
    internal static partial void obs_data_array_release(nint array);

    [LibraryImport(Library)]
    internal static partial nuint obs_data_array_count(nint array);

    /// <summary>Returns a new reference.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_data_array_item(nint array, nuint idx);

    [LibraryImport(Library)]
    internal static partial nuint obs_data_array_push_back(nint array, nint obj);

    // --- Properties (used to enumerate devices, windows and monitors) ---------------------------------------

    /// <summary>Returns a properties object to free with <see cref="obs_properties_destroy"/>.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_get_source_properties(string id);

    /// <summary>Returns a properties object to free with <see cref="obs_properties_destroy"/>.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_source_properties(nint source);

    [LibraryImport(Library)]
    internal static partial void obs_properties_destroy(nint props);

    [LibraryImport(Library)]
    internal static partial nint obs_properties_first(nint props);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_properties_get(nint props, string property);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_property_next(nint* p);

    [LibraryImport(Library)]
    internal static partial nint obs_property_name(nint p);

    [LibraryImport(Library)]
    internal static partial ObsPropertyType obs_property_get_type(nint p);

    [LibraryImport(Library)]
    internal static partial ObsComboFormat obs_property_list_format(nint p);

    [LibraryImport(Library)]
    internal static partial nuint obs_property_list_item_count(nint p);

    [LibraryImport(Library)]
    internal static partial nint obs_property_list_item_name(nint p, nuint idx);

    [LibraryImport(Library)]
    internal static partial nint obs_property_list_item_string(nint p, nuint idx);

    [LibraryImport(Library)]
    internal static partial long obs_property_list_item_int(nint p, nuint idx);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_property_list_item_disabled(nint p, nuint idx);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_property_list_item_bool(nint property, nuint idx);

    [LibraryImport(Library)]
    internal static partial nint obs_property_description(nint property);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_property_enabled(nint property);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_property_visible(nint property);

    [LibraryImport(Library)]
    internal static partial long obs_property_int_min(nint property);

    [LibraryImport(Library)]
    internal static partial long obs_property_int_max(nint property);

    [LibraryImport(Library)]
    internal static partial long obs_property_int_step(nint property);

    [LibraryImport(Library)]
    internal static partial ObsNumberType obs_property_int_type(nint property);

    [LibraryImport(Library)]
    internal static partial nint obs_property_int_suffix(nint property);

    [LibraryImport(Library)]
    internal static partial double obs_property_float_min(nint property);

    [LibraryImport(Library)]
    internal static partial double obs_property_float_max(nint property);

    [LibraryImport(Library)]
    internal static partial double obs_property_float_step(nint property);

    [LibraryImport(Library)]
    internal static partial ObsNumberType obs_property_float_type(nint property);

    [LibraryImport(Library)]
    internal static partial nint obs_property_float_suffix(nint property);

    [LibraryImport(Library)]
    internal static partial ObsTextType obs_property_text_type(nint property);

    [LibraryImport(Library)]
    internal static partial ObsTextInfoType obs_property_text_info_type(nint property);

    [LibraryImport(Library)]
    internal static partial ObsPathType obs_property_path_type(nint property);

    [LibraryImport(Library)]
    internal static partial nint obs_property_path_filter(nint property);

    [LibraryImport(Library)]
    internal static partial nint obs_property_path_default_path(nint property);

    [LibraryImport(Library)]
    internal static partial ObsComboType obs_property_list_type(nint property);

    [LibraryImport(Library)]
    internal static partial ObsEditableListType obs_property_editable_list_type(nint property);

    [LibraryImport(Library)]
    internal static partial nint obs_property_editable_list_filter(nint property);

    [LibraryImport(Library)]
    internal static partial nint obs_property_editable_list_default_path(nint property);

    [LibraryImport(Library)]
    internal static partial ObsGroupType obs_property_group_type(nint property);

    [LibraryImport(Library)]
    internal static partial nint obs_property_group_content(nint property);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_property_group_checked(nint property);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool obs_property_button_clicked(nint property, nint props, nint obj);

    [LibraryImport(Library)]
    internal static partial void obs_properties_apply_settings(nint props, nint settings);

    /// <summary>Returns a new reference with the source type's defaults.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_get_source_defaults(string id);
}
