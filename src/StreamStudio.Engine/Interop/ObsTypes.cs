using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

// Types from the libobs 32.2.2 headers (x64). Sizes, field offsets and constant values are pinned by
// ObsLayoutTests, which compare them with the output of tests/StreamStudio.Engine.Tests/Layout/layout-check.c
// compiled against the 32.2.2 headers. C bool fields are bytes so every struct stays blittable.

internal enum VideoFormat
{
    None = 0,
    NV12 = 2,
    RGBA = 6,
    BGRA = 7,
}

internal enum VideoColorSpace
{
    Default = 0,
    Cs601 = 1,
    Cs709 = 2,
    Srgb = 3,
}

internal enum VideoRangeType
{
    Default = 0,
    Partial = 1,
    Full = 2,
}

internal enum ObsScaleType
{
    Disable = 0,
    Point = 1,
    Bicubic = 2,
    Bilinear = 3,
    Lanczos = 4,
    Area = 5,
}

internal enum SpeakerLayout
{
    Unknown = 0,
    Mono = 1,
    Stereo = 2,
}

internal enum ObsMonitoringType
{
    None = 0,
    MonitorOnly = 1,
    MonitorAndOutput = 2,
}

internal enum ObsBoundsType
{
    None = 0,
    Stretch = 1,
    ScaleInner = 2,
    ScaleOuter = 3,
    ScaleToWidth = 4,
    ScaleToHeight = 5,
    MaxOnly = 6,
}

internal enum ObsPropertyType
{
    Invalid = 0,
    Bool = 1,
    Int = 2,
    Float = 3,
    Text = 4,
    Path = 5,
    List = 6,
    Color = 7,
    Button = 8,
    Font = 9,
    EditableList = 10,
    FrameRate = 11,
    Group = 12,
    ColorAlpha = 13,
}

internal enum ObsComboFormat
{
    Invalid = 0,
    Int = 1,
    Float = 2,
    String = 3,
    Bool = 4,
}

internal enum ObsComboType
{
    Invalid = 0,
    Editable = 1,
    List = 2,
    Radio = 3,
}

internal enum ObsNumberType
{
    Scroller = 0,
    Slider = 1,
}

internal enum ObsTextType
{
    Default = 0,
    Password = 1,
    Multiline = 2,
    Info = 3,
}

internal enum ObsTextInfoType
{
    Normal = 0,
    Warning = 1,
    Error = 2,
}

internal enum ObsPathType
{
    File = 0,
    FileSave = 1,
    Directory = 2,
}

internal enum ObsEditableListType
{
    Strings = 0,
    Files = 1,
    FilesAndUrls = 2,
}

internal enum ObsGroupType
{
    Normal = 0,
    Checkable = 1,
}

internal enum ObsSourceType
{
    Input = 0,
    Filter = 1,
    Transition = 2,
    Scene = 3,
}

internal enum ObsOrderMovement
{
    MoveUp = 0,
    MoveDown = 1,
    MoveTop = 2,
    MoveBottom = 3,
}

internal enum ObsFaderType
{
    Cubic = 0,
    Iec = 1,
    Log = 2,
}

internal enum ObsPeakMeterType
{
    Sample = 0,
    TruePeak = 1,
}

internal enum ObsTaskType
{
    Ui = 0,
    Graphics = 1,
    Audio = 2,
    Destroy = 3,
}

internal enum ObsTransitionMode
{
    Auto = 0,
    Manual = 1,
}

internal enum ObsBlendingType
{
    Normal = 0,
    Additive = 1,
    Subtract = 2,
    Screen = 3,
    Multiply = 4,
    Lighten = 5,
    Darken = 6,
}

internal enum GsColorFormat
{
    Unknown = 0,
    A8 = 1,
    R8 = 2,
    Rgba = 3,
    Bgrx = 4,
    Bgra = 5,
}

internal enum GsZStencilFormat
{
    None = 0,
}

internal enum GsColorSpace
{
    Srgb = 0,
    Srgb16F = 1,
    Cs709Extended = 2,
    Cs709ScRgb = 3,
}

/// <summary><c>enum obs_allow_direct_render</c>: whether a filter may draw straight onto its parent.</summary>
internal enum ObsAllowDirectRender
{
    No = 0,
    Allow = 1,
}

/// <summary>Constants from obs.h, obs-defs.h, obs-source.h, obs-output.h and util/base.h.</summary>
internal static class ObsConst
{
    // OBS_VIDEO_* (obs_reset_video results)
    public const int VideoSuccess = 0;
    public const int VideoFail = -1;
    public const int VideoNotSupported = -2;
    public const int VideoInvalidParam = -3;
    public const int VideoCurrentlyActive = -4;
    public const int VideoModuleNotFound = -5;

    // MODULE_* (obs_open_module results)
    public const int ModuleSuccess = 0;
    public const int ModuleError = -1;
    public const int ModuleFileNotFound = -2;
    public const int ModuleMissingExports = -3;
    public const int ModuleIncompatibleVersion = -4;
    public const int ModuleHardcodedSkip = -5;

    // OBS_OUTPUT_* (stop codes)
    public const int OutputSuccess = 0;
    public const int OutputBadPath = -1;
    public const int OutputConnectFailed = -2;
    public const int OutputInvalidStream = -3;
    public const int OutputError = -4;
    public const int OutputDisconnected = -5;
    public const int OutputUnsupported = -6;
    public const int OutputNoSpace = -7;
    public const int OutputEncodeError = -8;

    // OBS_SOURCE_* output flags
    public const uint SourceVideo = 1 << 0;
    public const uint SourceAudio = 1 << 1;
    public const uint SourceAsync = 1 << 2;
    public const uint SourceComposite = 1 << 6;
    public const uint SourceDoNotDuplicate = 1 << 7;
    public const uint SourceDeprecated = 1 << 8;
    public const uint SourceDoNotSelfMonitor = 1 << 9;
    public const uint SourceCapDisabled = 1 << 10;
    public const uint SourceMonitorByDefault = 1 << 11;
    public const uint SourceControllableMedia = 1 << 13;

    // OBS_ALIGN_*
    public const uint AlignCenter = 0;
    public const uint AlignLeft = 1 << 0;
    public const uint AlignRight = 1 << 1;
    public const uint AlignTop = 1 << 2;
    public const uint AlignBottom = 1 << 3;

    // LOG_*
    public const int LogError = 100;
    public const int LogWarning = 200;
    public const int LogInfo = 300;
    public const int LogDebug = 400;

    // GS_CLEAR_*
    public const uint GsClearColor = 1 << 0;
    public const uint GsClearDepth = 1 << 1;
    public const uint GsClearStencil = 1 << 2;

    // GS_* texture flags
    public const uint GsDynamic = 1 << 1;

    // OBS_SERVICE_CONNECT_INFO_*
    public const uint ConnectInfoServerUrl = 0;
    public const uint ConnectInfoStreamKey = 2;
    public const uint ConnectInfoUsername = 4;
    public const uint ConnectInfoPassword = 6;
    public const uint ConnectInfoEncryptPassphrase = 8;
    public const uint ConnectInfoBearerToken = 10;

    public const int MaxAudioChannels = 8;
    public const int MaxAudioMixes = 6;
    public const int MaxChannels = 64;
}

/// <summary><c>struct obs_video_info</c> (56 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ObsVideoInfo
{
    public nint GraphicsModule;
    public uint FpsNum;
    public uint FpsDen;
    public uint BaseWidth;
    public uint BaseHeight;
    public uint OutputWidth;
    public uint OutputHeight;
    public VideoFormat OutputFormat;
    public uint Adapter;
    public byte GpuConversion;
    public VideoColorSpace Colorspace;
    public VideoRangeType Range;
    public ObsScaleType ScaleType;
}

/// <summary><c>struct obs_audio_info2</c> (16 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ObsAudioInfo2
{
    public uint SamplesPerSec;
    public SpeakerLayout Speakers;
    public uint MaxBufferingMs;
    public byte FixedBuffering;
}

/// <summary><c>struct vec2</c> (8 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Vec2
{
    public float X;
    public float Y;

    public Vec2(float x, float y)
    {
        X = x;
        Y = y;
    }
}

/// <summary><c>struct obs_transform_info</c> (44 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ObsTransformInfo
{
    public Vec2 Pos;
    public float Rot;
    public Vec2 Scale;
    public uint Alignment;
    public ObsBoundsType BoundsType;
    public uint BoundsAlignment;
    public Vec2 Bounds;
    public byte CropToBounds;
}

/// <summary><c>struct obs_sceneitem_crop</c> (16 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ObsSceneItemCrop
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

/// <summary>
/// <c>struct obs_service_info</c> (216 bytes: 27 pointers). Only the callbacks Stream Studio's relay service
/// needs are filled in; libobs treats the rest as "not supported".
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ObsServiceInfo
{
    public nint Id;
    public nint GetName;
    public nint Create;
    public nint Destroy;
    public nint Activate;
    public nint Deactivate;
    public nint Update;
    public nint GetDefaults;
    public nint GetProperties;
    public nint Initialize;
    public nint GetUrl;
    public nint GetKey;
    public nint GetUsername;
    public nint GetPassword;
    public nint Deprecated1;
    public nint ApplyEncoderSettings;
    public nint TypeData;
    public nint FreeTypeData;
    public nint GetOutputType;
    public nint GetSupportedResolutions;
    public nint GetMaxFps;
    public nint GetMaxBitrate;
    public nint GetSupportedVideoCodecs;
    public nint GetProtocol;
    public nint GetSupportedAudioCodecs;
    public nint GetConnectInfo;
    public nint CanTryToConnect;
}

/// <summary>
/// <c>struct obs_source_info</c> (424 bytes). Every callback is a raw function pointer; Stream Studio's own
/// filter fills in the few it needs and libobs treats the rest as "not supported".
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ObsSourceInfo
{
    public nint Id;
    public ObsSourceType Type;
    public uint OutputFlags;
    public nint GetName;
    public nint Create;
    public nint Destroy;
    public nint GetWidth;
    public nint GetHeight;
    public nint GetDefaults;
    public nint GetProperties;
    public nint Update;
    public nint Activate;
    public nint Deactivate;
    public nint Show;
    public nint Hide;
    public nint VideoTick;
    public nint VideoRender;
    public nint FilterVideo;
    public nint FilterAudio;
    public nint EnumActiveSources;
    public nint Save;
    public nint Load;
    public nint MouseClick;
    public nint MouseMove;
    public nint MouseWheel;
    public nint Focus;
    public nint KeyClick;
    public nint FilterRemove;
    public nint TypeData;
    public nint FreeTypeData;
    public nint AudioRender;
    public nint EnumAllSources;
    public nint TransitionStart;
    public nint TransitionStop;
    public nint GetDefaults2;
    public nint GetProperties2;
    public nint AudioMix;
    public uint IconType;
    public nint MediaPlayPause;
    public nint MediaRestart;
    public nint MediaStop;
    public nint MediaNext;
    public nint MediaPrevious;
    public nint MediaGetDuration;
    public nint MediaGetTime;
    public nint MediaSetTime;
    public nint MediaGetState;
    public uint Version;
    public nint UnversionedId;
    public nint MissingFiles;
    public nint VideoGetColorSpace;
    public nint FilterAdd;
    public nint GetDarkIcon;
    public nint GetLightIcon;
}
