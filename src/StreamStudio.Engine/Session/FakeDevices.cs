using System.Text.Json.Nodes;

namespace StreamStudio.Engine.Session;

/// <summary>
/// Made-up cameras and capture cards, shaped like win-dshow's lists, for tests and screenshots of a test copy of the
/// app. That copy has its camera and sound plugins switched off, so her real devices are never listed or opened; this
/// stands in for them. Used only when a test asks for it with <see cref="Variable"/> in a copy with its own data root.
/// </summary>
internal static class FakeDevices
{
    internal const string Variable = "STREAMSTUDIO_TEST_FAKE_DEVICES";
    internal const string CaptureCard = "Sample HDR capture card";
    internal const string CaptureCardId = CaptureCard + @":\\?\fake#capture#0";
    internal const string Webcam = "Sample webcam";
    private const string DataRootVariable = "STREAMSTUDIO_DATA_ROOT";

    /// <summary>The kinds of the switched-off camera and sound plugins, still offered so the app looks as it does for her.</summary>
    internal static readonly string[] Kinds = ["dshow_input", "wasapi_input_capture", "wasapi_output_capture", "wasapi_process_output_capture"];

    internal static bool Enabled(Func<string, string?> environment) =>
        string.Equals(environment(Variable), "1", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(environment(DataRootVariable));

    /// <summary>The made-up list for one of a camera source's properties, or null for a property without one.</summary>
    internal static JsonArray? Items(string kind, string propertyName) => kind != "dshow_input" ? null : propertyName switch
    {
        "video_device_id" => List((CaptureCard, CaptureCardId), (Webcam, Webcam + @":\\?\fake#webcam#0")),
        "audio_device_id" => List((CaptureCard, CaptureCard + @":\\?\fake#capture-audio#0"), ("Sample microphone", @"Sample microphone:\\?\fake#mic#0")),
        "resolution" => List(("1920x1080", "1920x1080"), ("2560x1440", "2560x1440"), ("1280x720", "1280x720")),
        "frame_interval" => List(("Match Output FPS", -1L), ("Highest FPS", 0L), ("60", 166667L), ("30", 333333L)),
        "video_format" => List(("Any", 0L), ("NV12", 201L), ("P010", 204L), ("YUY2", 301L)),
        _ => null,
    };

    private static JsonArray List(params (string Name, string Value)[] items) =>
        new(items.Select(i => (JsonNode)new JsonObject { ["itemName"] = i.Name, ["itemEnabled"] = true, ["itemValue"] = i.Value }).ToArray());

    private static JsonArray List(params (string Name, long Value)[] items) =>
        new(items.Select(i => (JsonNode)new JsonObject { ["itemName"] = i.Name, ["itemEnabled"] = true, ["itemValue"] = i.Value }).ToArray());
}
