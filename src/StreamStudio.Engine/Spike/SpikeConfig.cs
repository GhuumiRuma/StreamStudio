using System.Text.Json;

namespace StreamStudio.Engine.Spike;

/// <summary>
/// What the M0 feasibility check does, read from the JSON file passed with <c>--ss-spike=</c>. Spike only: it
/// proves libobs 32.2.2 works inside Stream Studio's own host before the real engine is built on it.
/// </summary>
internal sealed record SpikeConfig
{
    /// <summary>Where the report, logs and pictures go.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>A local RTMP server (127.0.0.1 only), for example <c>rtmp://127.0.0.1:19435</c>. No server, no stream tests.</summary>
    public string? Server { get; init; }

    public string? Key { get; init; }

    public int StreamSeconds { get; init; } = 20;

    /// <summary>"nvenc" and/or "x264", streamed one after the other.</summary>
    public IReadOnlyList<string> Encoders { get; init; } = ["nvenc", "x264"];

    public int VideoBitrateKbps { get; init; } = 6000;

    public bool TestWindow { get; init; } = true;

    public bool MonitorCapture { get; init; } = true;

    /// <summary>
    /// Diagnostic: other windows to capture, each found by part of its window-list entry ("title:class:exe"). Only
    /// how much of each picture isn't black is reported; nothing is saved.
    /// </summary>
    public IReadOnlyList<string> ProbeWindows { get; init; } = [];

    /// <summary>How long to measure the preview with nothing streaming.</summary>
    public int PreviewSeconds { get; init; } = 10;

    /// <summary>How long to wait for the owner to stop streaming before skipping a stream test.</summary>
    public int LiveWaitSeconds { get; init; } = 600;

    /// <summary>The test page for the browser source; defaults to <c>Spike\spike.html</c> next to the engine.</summary>
    public string? Page { get; init; }

    public static SpikeConfig Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var output = String(root, "outputDir") ?? throw new InvalidDataException("outputDir is required.");
        var server = String(root, "server");
        if (server is not null && !server.StartsWith("rtmp://127.0.0.1:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The spike only streams to rtmp://127.0.0.1.");
        }

        var config = new SpikeConfig
        {
            OutputDirectory = Path.GetFullPath(output),
            Server = server,
            Key = String(root, "key"),
            Page = String(root, "page"),
        };

        if (root.TryGetProperty("encoders", out var encoders) && encoders.ValueKind == JsonValueKind.Array)
        {
            config = config with { Encoders = [.. encoders.EnumerateArray().Select(e => e.GetString() ?? string.Empty)] };
        }

        if (root.TryGetProperty("probeWindows", out var probes) && probes.ValueKind == JsonValueKind.Array)
        {
            config = config with { ProbeWindows = [.. probes.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0)] };
        }

        return config with
        {
            StreamSeconds = Int(root, "streamSeconds") ?? config.StreamSeconds,
            VideoBitrateKbps = Int(root, "videoBitrateKbps") ?? config.VideoBitrateKbps,
            TestWindow = Bool(root, "testWindow") ?? config.TestWindow,
            MonitorCapture = Bool(root, "monitorCapture") ?? config.MonitorCapture,
            PreviewSeconds = Int(root, "previewSeconds") ?? config.PreviewSeconds,
            LiveWaitSeconds = Int(root, "liveWaitSeconds") ?? config.LiveWaitSeconds,
        };
    }

    private static string? String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

    private static bool? Bool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
}
