/* Prints the sizes, field offsets and constant values of the libobs 32.2.2 types that Stream Studio's engine
   binds (src/StreamStudio.Engine/Interop). ObsLayoutTests compares the C# bindings with this program's output,
   which is checked in as libobs-32.2.2-layout.txt.

   To regenerate it (only needed when moving to another libobs version), from a "x64 Native Tools" prompt:
     git clone --depth 1 --branch 32.2.2 https://github.com/obsproject/obs-studio obs-src
     cl /nologo /W3 /I. /Iobs-src\libobs layout-check.c /Fe:layout-check.exe
     layout-check.exe > libobs-32.2.2-layout.txt
   obsconfig.h stands in for the header that OBS's CMake build generates. */
#include <stdio.h>
#include <stddef.h>
#include <obs.h>
#include <obs-service.h>
#include <callback/calldata.h>

#define SZ(t) printf("size %s %zu\n", #t, sizeof(struct t))
#define OFF(t, f) printf("offset %s.%s %zu\n", #t, #f, offsetof(struct t, f))
#define VAL(e) printf("value %s %d\n", #e, (int)(e))

int main(void)
{
	SZ(obs_video_info);
	OFF(obs_video_info, graphics_module); OFF(obs_video_info, fps_num); OFF(obs_video_info, fps_den);
	OFF(obs_video_info, base_width); OFF(obs_video_info, base_height); OFF(obs_video_info, output_width);
	OFF(obs_video_info, output_height); OFF(obs_video_info, output_format); OFF(obs_video_info, adapter);
	OFF(obs_video_info, gpu_conversion); OFF(obs_video_info, colorspace); OFF(obs_video_info, range);
	OFF(obs_video_info, scale_type);

	SZ(obs_audio_info);
	OFF(obs_audio_info, samples_per_sec); OFF(obs_audio_info, speakers);
	SZ(obs_audio_info2);
	OFF(obs_audio_info2, samples_per_sec); OFF(obs_audio_info2, speakers); OFF(obs_audio_info2, max_buffering_ms); OFF(obs_audio_info2, fixed_buffering);

	SZ(vec2);
	SZ(vec4);
	SZ(obs_transform_info);
	OFF(obs_transform_info, pos); OFF(obs_transform_info, rot); OFF(obs_transform_info, scale);
	OFF(obs_transform_info, alignment); OFF(obs_transform_info, bounds_type); OFF(obs_transform_info, bounds_alignment);
	OFF(obs_transform_info, bounds); OFF(obs_transform_info, crop_to_bounds);

	SZ(obs_sceneitem_crop);
	OFF(obs_sceneitem_crop, left); OFF(obs_sceneitem_crop, top); OFF(obs_sceneitem_crop, right); OFF(obs_sceneitem_crop, bottom);

	SZ(obs_service_info);
	OFF(obs_service_info, id); OFF(obs_service_info, get_name); OFF(obs_service_info, create); OFF(obs_service_info, destroy);
	OFF(obs_service_info, activate); OFF(obs_service_info, deactivate); OFF(obs_service_info, update); OFF(obs_service_info, get_defaults);
	OFF(obs_service_info, get_properties); OFF(obs_service_info, initialize); OFF(obs_service_info, get_url); OFF(obs_service_info, get_key);
	OFF(obs_service_info, get_username); OFF(obs_service_info, get_password); OFF(obs_service_info, deprecated_1);
	OFF(obs_service_info, apply_encoder_settings); OFF(obs_service_info, type_data); OFF(obs_service_info, free_type_data);
	OFF(obs_service_info, get_output_type); OFF(obs_service_info, get_supported_resolutions); OFF(obs_service_info, get_max_fps);
	OFF(obs_service_info, get_max_bitrate); OFF(obs_service_info, get_supported_video_codecs); OFF(obs_service_info, get_protocol);
	OFF(obs_service_info, get_supported_audio_codecs); OFF(obs_service_info, get_connect_info); OFF(obs_service_info, can_try_to_connect);

	SZ(obs_source_info);
	OFF(obs_source_info, id); OFF(obs_source_info, type); OFF(obs_source_info, output_flags); OFF(obs_source_info, get_name);
	OFF(obs_source_info, create); OFF(obs_source_info, destroy); OFF(obs_source_info, get_width); OFF(obs_source_info, get_height);
	OFF(obs_source_info, get_defaults); OFF(obs_source_info, get_properties); OFF(obs_source_info, update);
	OFF(obs_source_info, activate); OFF(obs_source_info, deactivate); OFF(obs_source_info, show); OFF(obs_source_info, hide);
	OFF(obs_source_info, video_tick); OFF(obs_source_info, video_render); OFF(obs_source_info, filter_video);
	OFF(obs_source_info, filter_audio); OFF(obs_source_info, enum_active_sources); OFF(obs_source_info, save);
	OFF(obs_source_info, load); OFF(obs_source_info, mouse_click); OFF(obs_source_info, mouse_move);
	OFF(obs_source_info, mouse_wheel); OFF(obs_source_info, focus); OFF(obs_source_info, key_click);
	OFF(obs_source_info, filter_remove); OFF(obs_source_info, type_data); OFF(obs_source_info, free_type_data);
	OFF(obs_source_info, audio_render); OFF(obs_source_info, enum_all_sources); OFF(obs_source_info, transition_start);
	OFF(obs_source_info, transition_stop); OFF(obs_source_info, get_defaults2); OFF(obs_source_info, get_properties2);
	OFF(obs_source_info, audio_mix); OFF(obs_source_info, icon_type); OFF(obs_source_info, media_play_pause);
	OFF(obs_source_info, media_restart); OFF(obs_source_info, media_stop); OFF(obs_source_info, media_next);
	OFF(obs_source_info, media_previous); OFF(obs_source_info, media_get_duration); OFF(obs_source_info, media_get_time);
	OFF(obs_source_info, media_set_time); OFF(obs_source_info, media_get_state); OFF(obs_source_info, version);
	OFF(obs_source_info, unversioned_id); OFF(obs_source_info, missing_files); OFF(obs_source_info, video_get_color_space);
	OFF(obs_source_info, filter_add); OFF(obs_source_info, get_dark_icon); OFF(obs_source_info, get_light_icon);

	SZ(calldata);
	OFF(calldata, stack); OFF(calldata, size); OFF(calldata, capacity); OFF(calldata, fixed);

	printf("value MAX_AUDIO_CHANNELS %d\n", MAX_AUDIO_CHANNELS);
	printf("value MAX_AUDIO_MIXES %d\n", MAX_AUDIO_MIXES);
	printf("value MAX_CHANNELS %d\n", MAX_CHANNELS);
	printf("value LIBOBS_API_VER %d\n", LIBOBS_API_VER);

	VAL(VIDEO_FORMAT_NV12); VAL(VIDEO_FORMAT_I420); VAL(VIDEO_FORMAT_BGRA); VAL(VIDEO_FORMAT_RGBA);
	VAL(VIDEO_CS_DEFAULT); VAL(VIDEO_CS_709); VAL(VIDEO_CS_SRGB);
	VAL(VIDEO_RANGE_DEFAULT); VAL(VIDEO_RANGE_PARTIAL); VAL(VIDEO_RANGE_FULL);
	VAL(OBS_SCALE_DISABLE); VAL(OBS_SCALE_POINT); VAL(OBS_SCALE_BICUBIC); VAL(OBS_SCALE_BILINEAR); VAL(OBS_SCALE_LANCZOS); VAL(OBS_SCALE_AREA);
	VAL(SPEAKERS_MONO); VAL(SPEAKERS_STEREO);
	VAL(OBS_VIDEO_SUCCESS); VAL(OBS_VIDEO_FAIL); VAL(OBS_VIDEO_NOT_SUPPORTED); VAL(OBS_VIDEO_INVALID_PARAM); VAL(OBS_VIDEO_CURRENTLY_ACTIVE); VAL(OBS_VIDEO_MODULE_NOT_FOUND);
	VAL(MODULE_SUCCESS); VAL(MODULE_ERROR); VAL(MODULE_FILE_NOT_FOUND); VAL(MODULE_MISSING_EXPORTS); VAL(MODULE_INCOMPATIBLE_VER); VAL(MODULE_HARDCODED_SKIP);
	VAL(GS_RGBA); VAL(GS_BGRA); VAL(GS_BGRX);
	VAL(GS_CLEAR_COLOR); VAL(GS_BLEND_ONE); VAL(GS_BLEND_ZERO);
	VAL(GS_DYNAMIC);
	VAL(GS_CS_SRGB);
	VAL(OBS_NO_DIRECT_RENDERING); VAL(OBS_ALLOW_DIRECT_RENDERING);
	VAL(OBS_EFFECT_DEFAULT); VAL(OBS_EFFECT_OPAQUE); VAL(OBS_EFFECT_BICUBIC); VAL(OBS_EFFECT_LANCZOS); VAL(OBS_EFFECT_AREA);
	VAL(OBS_MONITORING_TYPE_NONE); VAL(OBS_MONITORING_TYPE_MONITOR_ONLY); VAL(OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT);
	VAL(OBS_BOUNDS_NONE); VAL(OBS_BOUNDS_STRETCH); VAL(OBS_BOUNDS_SCALE_INNER); VAL(OBS_BOUNDS_SCALE_OUTER); VAL(OBS_BOUNDS_SCALE_TO_WIDTH); VAL(OBS_BOUNDS_SCALE_TO_HEIGHT); VAL(OBS_BOUNDS_MAX_ONLY);
	VAL(OBS_ALIGN_CENTER); VAL(OBS_ALIGN_LEFT); VAL(OBS_ALIGN_RIGHT); VAL(OBS_ALIGN_TOP); VAL(OBS_ALIGN_BOTTOM);
	VAL(OBS_PROPERTY_LIST); VAL(OBS_COMBO_FORMAT_STRING); VAL(OBS_COMBO_FORMAT_INT);
	VAL(OBS_DATA_STRING); VAL(OBS_DATA_NUMBER); VAL(OBS_DATA_BOOLEAN); VAL(OBS_DATA_OBJECT); VAL(OBS_DATA_ARRAY);
	VAL(OBS_SOURCE_TYPE_INPUT); VAL(OBS_SOURCE_TYPE_FILTER); VAL(OBS_SOURCE_TYPE_TRANSITION); VAL(OBS_SOURCE_TYPE_SCENE);
	VAL(OBS_OUTPUT_SUCCESS); VAL(OBS_OUTPUT_BAD_PATH); VAL(OBS_OUTPUT_CONNECT_FAILED); VAL(OBS_OUTPUT_INVALID_STREAM); VAL(OBS_OUTPUT_ERROR); VAL(OBS_OUTPUT_DISCONNECTED); VAL(OBS_OUTPUT_UNSUPPORTED); VAL(OBS_OUTPUT_NO_SPACE); VAL(OBS_OUTPUT_ENCODE_ERROR);
	VAL(OBS_FADER_CUBIC); VAL(OBS_FADER_IEC); VAL(OBS_FADER_LOG);
	VAL(SAMPLE_PEAK_METER); VAL(TRUE_PEAK_METER);
	VAL(OBS_SOURCE_VIDEO); VAL(OBS_SOURCE_AUDIO); VAL(OBS_SOURCE_ASYNC);
	VAL(OBS_SERVICE_CONNECT_INFO_SERVER_URL); VAL(OBS_SERVICE_CONNECT_INFO_STREAM_KEY);
	VAL(LOG_ERROR); VAL(LOG_WARNING); VAL(LOG_INFO); VAL(LOG_DEBUG);
	VAL(OBS_ORDER_MOVE_UP); VAL(OBS_ORDER_MOVE_DOWN); VAL(OBS_ORDER_MOVE_TOP); VAL(OBS_ORDER_MOVE_BOTTOM);
	return 0;
}
