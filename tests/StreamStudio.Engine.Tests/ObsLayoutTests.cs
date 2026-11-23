using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The libobs bindings must match libobs 32.2.2 exactly. The expected values come from Layout/layout-check.c,
/// compiled with MSVC x64 against the 32.2.2 headers (see that file for how to regenerate them).
/// </summary>
public sealed class ObsLayoutTests
{
    private static readonly Dictionary<string, Type> Structs = new()
    {
        ["obs_video_info"] = typeof(ObsVideoInfo),
        ["obs_audio_info2"] = typeof(ObsAudioInfo2),
        ["vec2"] = typeof(Vec2),
        ["obs_transform_info"] = typeof(ObsTransformInfo),
        ["obs_sceneitem_crop"] = typeof(ObsSceneItemCrop),
        ["obs_service_info"] = typeof(ObsServiceInfo),
        ["obs_source_info"] = typeof(ObsSourceInfo),
    };

    private static readonly Dictionary<string, long> Constants = new()
    {
        ["MAX_AUDIO_CHANNELS"] = ObsConst.MaxAudioChannels,
        ["MAX_AUDIO_MIXES"] = ObsConst.MaxAudioMixes,
        ["MAX_CHANNELS"] = ObsConst.MaxChannels,
        ["LIBOBS_API_VER"] = (int)Obs.ExpectedVersion,
        ["VIDEO_FORMAT_NV12"] = (int)VideoFormat.NV12,
        ["VIDEO_FORMAT_BGRA"] = (int)VideoFormat.BGRA,
        ["VIDEO_FORMAT_RGBA"] = (int)VideoFormat.RGBA,
        ["VIDEO_CS_DEFAULT"] = (int)VideoColorSpace.Default,
        ["VIDEO_CS_709"] = (int)VideoColorSpace.Cs709,
        ["VIDEO_CS_SRGB"] = (int)VideoColorSpace.Srgb,
        ["VIDEO_RANGE_DEFAULT"] = (int)VideoRangeType.Default,
        ["VIDEO_RANGE_PARTIAL"] = (int)VideoRangeType.Partial,
        ["VIDEO_RANGE_FULL"] = (int)VideoRangeType.Full,
        ["OBS_SCALE_DISABLE"] = (int)ObsScaleType.Disable,
        ["OBS_SCALE_POINT"] = (int)ObsScaleType.Point,
        ["OBS_SCALE_BICUBIC"] = (int)ObsScaleType.Bicubic,
        ["OBS_SCALE_BILINEAR"] = (int)ObsScaleType.Bilinear,
        ["OBS_SCALE_LANCZOS"] = (int)ObsScaleType.Lanczos,
        ["OBS_SCALE_AREA"] = (int)ObsScaleType.Area,
        ["SPEAKERS_MONO"] = (int)SpeakerLayout.Mono,
        ["SPEAKERS_STEREO"] = (int)SpeakerLayout.Stereo,
        ["OBS_VIDEO_SUCCESS"] = ObsConst.VideoSuccess,
        ["OBS_VIDEO_FAIL"] = ObsConst.VideoFail,
        ["OBS_VIDEO_NOT_SUPPORTED"] = ObsConst.VideoNotSupported,
        ["OBS_VIDEO_INVALID_PARAM"] = ObsConst.VideoInvalidParam,
        ["OBS_VIDEO_CURRENTLY_ACTIVE"] = ObsConst.VideoCurrentlyActive,
        ["OBS_VIDEO_MODULE_NOT_FOUND"] = ObsConst.VideoModuleNotFound,
        ["MODULE_SUCCESS"] = ObsConst.ModuleSuccess,
        ["MODULE_ERROR"] = ObsConst.ModuleError,
        ["MODULE_FILE_NOT_FOUND"] = ObsConst.ModuleFileNotFound,
        ["MODULE_MISSING_EXPORTS"] = ObsConst.ModuleMissingExports,
        ["MODULE_INCOMPATIBLE_VER"] = ObsConst.ModuleIncompatibleVersion,
        ["MODULE_HARDCODED_SKIP"] = ObsConst.ModuleHardcodedSkip,
        ["GS_RGBA"] = (int)GsColorFormat.Rgba,
        ["GS_BGRA"] = (int)GsColorFormat.Bgra,
        ["GS_BGRX"] = (int)GsColorFormat.Bgrx,
        ["GS_CLEAR_COLOR"] = ObsConst.GsClearColor,
        ["GS_BLEND_ONE"] = (int)GsBlendType.One,
        ["GS_BLEND_ZERO"] = (int)GsBlendType.Zero,
        ["GS_DYNAMIC"] = ObsConst.GsDynamic,
        ["GS_CS_SRGB"] = (int)GsColorSpace.Srgb,
        ["OBS_NO_DIRECT_RENDERING"] = (int)ObsAllowDirectRender.No,
        ["OBS_ALLOW_DIRECT_RENDERING"] = (int)ObsAllowDirectRender.Allow,
        ["OBS_MONITORING_TYPE_NONE"] = (int)ObsMonitoringType.None,
        ["OBS_MONITORING_TYPE_MONITOR_ONLY"] = (int)ObsMonitoringType.MonitorOnly,
        ["OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT"] = (int)ObsMonitoringType.MonitorAndOutput,
        ["OBS_BOUNDS_NONE"] = (int)ObsBoundsType.None,
        ["OBS_BOUNDS_STRETCH"] = (int)ObsBoundsType.Stretch,
        ["OBS_BOUNDS_SCALE_INNER"] = (int)ObsBoundsType.ScaleInner,
        ["OBS_BOUNDS_SCALE_OUTER"] = (int)ObsBoundsType.ScaleOuter,
        ["OBS_BOUNDS_SCALE_TO_WIDTH"] = (int)ObsBoundsType.ScaleToWidth,
        ["OBS_BOUNDS_SCALE_TO_HEIGHT"] = (int)ObsBoundsType.ScaleToHeight,
        ["OBS_BOUNDS_MAX_ONLY"] = (int)ObsBoundsType.MaxOnly,
        ["OBS_ALIGN_CENTER"] = ObsConst.AlignCenter,
        ["OBS_ALIGN_LEFT"] = ObsConst.AlignLeft,
        ["OBS_ALIGN_RIGHT"] = ObsConst.AlignRight,
        ["OBS_ALIGN_TOP"] = ObsConst.AlignTop,
        ["OBS_ALIGN_BOTTOM"] = ObsConst.AlignBottom,
        ["OBS_PROPERTY_LIST"] = (int)ObsPropertyType.List,
        ["OBS_COMBO_FORMAT_STRING"] = (int)ObsComboFormat.String,
        ["OBS_COMBO_FORMAT_INT"] = (int)ObsComboFormat.Int,
        ["OBS_SOURCE_TYPE_INPUT"] = (int)ObsSourceType.Input,
        ["OBS_SOURCE_TYPE_FILTER"] = (int)ObsSourceType.Filter,
        ["OBS_SOURCE_TYPE_TRANSITION"] = (int)ObsSourceType.Transition,
        ["OBS_SOURCE_TYPE_SCENE"] = (int)ObsSourceType.Scene,
        ["OBS_OUTPUT_SUCCESS"] = ObsConst.OutputSuccess,
        ["OBS_OUTPUT_BAD_PATH"] = ObsConst.OutputBadPath,
        ["OBS_OUTPUT_CONNECT_FAILED"] = ObsConst.OutputConnectFailed,
        ["OBS_OUTPUT_INVALID_STREAM"] = ObsConst.OutputInvalidStream,
        ["OBS_OUTPUT_ERROR"] = ObsConst.OutputError,
        ["OBS_OUTPUT_DISCONNECTED"] = ObsConst.OutputDisconnected,
        ["OBS_OUTPUT_UNSUPPORTED"] = ObsConst.OutputUnsupported,
        ["OBS_OUTPUT_NO_SPACE"] = ObsConst.OutputNoSpace,
        ["OBS_OUTPUT_ENCODE_ERROR"] = ObsConst.OutputEncodeError,
        ["OBS_FADER_CUBIC"] = (int)ObsFaderType.Cubic,
        ["OBS_FADER_IEC"] = (int)ObsFaderType.Iec,
        ["OBS_FADER_LOG"] = (int)ObsFaderType.Log,
        ["SAMPLE_PEAK_METER"] = (int)ObsPeakMeterType.Sample,
        ["TRUE_PEAK_METER"] = (int)ObsPeakMeterType.TruePeak,
        ["OBS_SOURCE_VIDEO"] = ObsConst.SourceVideo,
        ["OBS_SOURCE_AUDIO"] = ObsConst.SourceAudio,
        ["OBS_SOURCE_ASYNC"] = ObsConst.SourceAsync,
        ["OBS_SERVICE_CONNECT_INFO_SERVER_URL"] = ObsConst.ConnectInfoServerUrl,
        ["OBS_SERVICE_CONNECT_INFO_STREAM_KEY"] = ObsConst.ConnectInfoStreamKey,
        ["LOG_ERROR"] = ObsConst.LogError,
        ["LOG_WARNING"] = ObsConst.LogWarning,
        ["LOG_INFO"] = ObsConst.LogInfo,
        ["LOG_DEBUG"] = ObsConst.LogDebug,
        ["OBS_ORDER_MOVE_UP"] = (int)ObsOrderMovement.MoveUp,
        ["OBS_ORDER_MOVE_DOWN"] = (int)ObsOrderMovement.MoveDown,
        ["OBS_ORDER_MOVE_TOP"] = (int)ObsOrderMovement.MoveTop,
        ["OBS_ORDER_MOVE_BOTTOM"] = (int)ObsOrderMovement.MoveBottom,
    };

    private static readonly Lazy<HeaderLayout> Headers = new(HeaderLayout.Load);

    public static TheoryData<string> BoundStructs => new(Structs.Keys);

    public static TheoryData<string> BoundConstants => new(Constants.Keys);

    [Theory]
    [MemberData(nameof(BoundStructs))]
    public void Struct_size_matches_the_headers(string cName)
    {
        var type = Structs[cName];
        Assert.Equal(Headers.Value.Sizes[cName], Marshal.SizeOf(type));
        Assert.Equal(Headers.Value.Sizes[cName], RuntimeHelpers.SizeOf(type.TypeHandle));
    }

    [Theory]
    [MemberData(nameof(BoundStructs))]
    public void Every_field_is_bound_at_the_headers_offset(string cName)
    {
        var type = Structs[cName];
        var expected = Headers.Value.Offsets
            .Where(o => o.Key.StartsWith(cName + ".", StringComparison.Ordinal))
            .ToDictionary(o => ToPascalCase(o.Key[(cName.Length + 1)..]), o => o.Value);
        if (expected.Count == 0)
        {
            // vec2's fields sit in an anonymous union, so the checker only prints its size.
            expected = new() { ["X"] = 0, ["Y"] = 4 };
        }

        var actual = type.GetFields(BindingFlags.Public | BindingFlags.Instance)
            .ToDictionary(f => f.Name, f => (int)Marshal.OffsetOf(type, f.Name));
        Assert.Equal(expected.OrderBy(p => p.Value), actual.OrderBy(p => p.Value));
    }

    [Theory]
    [MemberData(nameof(BoundConstants))]
    public void Constant_matches_the_headers(string cName)
    {
        Assert.True(Headers.Value.Values.TryGetValue(cName, out var expected), $"{cName} isn't in the checker's output.");
        Assert.Equal(expected, Constants[cName]);
    }

    [Fact]
    public void Expected_version_is_32_2_2()
    {
        Assert.Equal("32.2.2", Obs.ExpectedVersionString);
        Assert.Equal((32u << 24) | (2u << 16) | 2u, Obs.ExpectedVersion);
    }

    [Fact]
    public void Bound_structs_stay_blittable()
    {
        foreach (var type in Structs.Values)
        {
            Assert.True(type.IsLayoutSequential, type.Name);
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                var fieldType = field.FieldType.IsEnum ? Enum.GetUnderlyingType(field.FieldType) : field.FieldType;
                Assert.True(fieldType.IsPrimitive || fieldType == typeof(Vec2), $"{type.Name}.{field.Name} is {fieldType.Name}");
                Assert.NotEqual(typeof(bool), fieldType);
            }
        }
    }

    internal static string ToPascalCase(string snake)
    {
        var builder = new StringBuilder(snake.Length);
        foreach (var part in snake.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            builder.Append(char.ToUpperInvariant(part[0])).Append(part.AsSpan(1));
        }

        return builder.ToString();
    }

    private sealed class HeaderLayout
    {
        public Dictionary<string, int> Sizes { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> Offsets { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, long> Values { get; } = new(StringComparer.Ordinal);

        public static HeaderLayout Load()
        {
            var layout = new HeaderLayout();
            var path = Path.Combine(AppContext.BaseDirectory, "Layout", "libobs-32.2.2-layout.txt");
            foreach (var line in File.ReadLines(path))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 3)
                {
                    continue;
                }

                var value = long.Parse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                switch (parts[0])
                {
                    case "size":
                        layout.Sizes[parts[1]] = (int)value;
                        break;
                    case "offset":
                        layout.Offsets[parts[1]] = (int)value;
                        break;
                    case "value":
                        layout.Values[parts[1]] = value;
                        break;
                }
            }

            return layout;
        }
    }
}
