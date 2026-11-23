using System.Globalization;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Requests;

/// <summary>The names and numbers obs-websocket 5 uses for libobs values, so the app reads them as it does from OBS.</summary>
internal static class ObsNames
{
    public const string OutputStarting = "OBS_WEBSOCKET_OUTPUT_STARTING";
    public const string OutputStarted = "OBS_WEBSOCKET_OUTPUT_STARTED";
    public const string OutputStopping = "OBS_WEBSOCKET_OUTPUT_STOPPING";
    public const string OutputStopped = "OBS_WEBSOCKET_OUTPUT_STOPPED";
    public const string OutputReconnecting = "OBS_WEBSOCKET_OUTPUT_RECONNECTING";
    public const string OutputReconnected = "OBS_WEBSOCKET_OUTPUT_RECONNECTED";

    private static readonly string[] SourceTypes =
    [
        "OBS_SOURCE_TYPE_INPUT",
        "OBS_SOURCE_TYPE_FILTER",
        "OBS_SOURCE_TYPE_TRANSITION",
        "OBS_SOURCE_TYPE_SCENE",
    ];

    private static readonly string[] MonitoringTypes =
    [
        "OBS_MONITORING_TYPE_NONE",
        "OBS_MONITORING_TYPE_MONITOR_ONLY",
        "OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT",
    ];

    private static readonly string[] BoundsTypes =
    [
        "OBS_BOUNDS_NONE",
        "OBS_BOUNDS_STRETCH",
        "OBS_BOUNDS_SCALE_INNER",
        "OBS_BOUNDS_SCALE_OUTER",
        "OBS_BOUNDS_SCALE_TO_WIDTH",
        "OBS_BOUNDS_SCALE_TO_HEIGHT",
        "OBS_BOUNDS_MAX_ONLY",
    ];

    private static readonly string[] BlendingTypes =
    [
        "OBS_BLEND_NORMAL",
        "OBS_BLEND_ADDITIVE",
        "OBS_BLEND_SUBTRACT",
        "OBS_BLEND_SCREEN",
        "OBS_BLEND_MULTIPLY",
        "OBS_BLEND_LIGHTEN",
        "OBS_BLEND_DARKEN",
    ];

    // Like obs-websocket's JSON enum mapping, an unknown value is written as the first name in the list.
    public static string SourceType(ObsSourceType type) => Name(SourceTypes, (int)type);

    public static string Monitoring(ObsMonitoringType type) => Name(MonitoringTypes, (int)type);

    public static string Bounds(ObsBoundsType type) => Name(BoundsTypes, (int)type);

    public static string Blending(ObsBlendingType type) => Name(BlendingTypes, (int)type);

    public static bool TryParseMonitoring(string text, out ObsMonitoringType type)
    {
        var index = Array.IndexOf(MonitoringTypes, text);
        type = index < 0 ? ObsMonitoringType.None : (ObsMonitoringType)index;
        return index >= 0;
    }

    private static readonly string[] ScaleFilterNames =
    [
        "OBS_SCALE_DISABLE",
        "OBS_SCALE_POINT",
        "OBS_SCALE_BICUBIC",
        "OBS_SCALE_BILINEAR",
        "OBS_SCALE_LANCZOS",
        "OBS_SCALE_AREA",
    ];

    public static string ScaleFilter(ObsScaleType type) => Name(ScaleFilterNames, (int)type);

    public static bool TryParseScaleFilter(string text, out ObsScaleType type)
    {
        var index = Array.IndexOf(ScaleFilterNames, text);
        type = index < 0 ? ObsScaleType.Disable : (ObsScaleType)index;
        return index >= 0;
    }

    public static bool TryParseBlending(string text, out ObsBlendingType type)
    {
        var index = Array.IndexOf(BlendingTypes, text);
        type = index < 0 ? ObsBlendingType.Normal : (ObsBlendingType)index;
        return index >= 0;
    }

    public static bool TryParseBounds(string text, out ObsBoundsType type)
    {
        var index = Array.IndexOf(BoundsTypes, text);
        type = index < 0 ? ObsBoundsType.None : (ObsBoundsType)index;
        return index >= 0;
    }

    /// <summary>libobs' obs_mul_to_db (silence is minus infinity).</summary>
    public static float MulToDb(float mul) => mul == 0f ? float.NegativeInfinity : 20f * MathF.Log10(mul);

    /// <summary>libobs' obs_db_to_mul.</summary>
    public static float DbToMul(float db) => float.IsFinite(db) ? MathF.Pow(10f, db / 20f) : 0f;

    /// <summary>obs-websocket reports silence as -100 dB rather than minus infinity.</summary>
    public static double DbForJson(double db) => double.IsNegativeInfinity(db) ? -100.0 : db;

    /// <summary>obs-websocket's DurationToTimecode: HH:MM:SS.mmm.</summary>
    public static string Timecode(ulong milliseconds)
    {
        var seconds = milliseconds / 1000UL;
        var minutes = seconds / 60UL;
        return string.Create(CultureInfo.InvariantCulture,
            $"{minutes / 60UL:00}:{minutes % 60UL:00}:{seconds % 60UL:00}.{milliseconds % 1000UL:000}");
    }

    private static string Name(string[] names, int value) => value >= 0 && value < names.Length ? names[value] : names[0];
}
