using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs;

/// <summary>obs-websocket v5 event subscription bits (sent in Identify / Reidentify).</summary>
public static class ObsEventSubscriptions
{
    public const int General = 1;
    public const int Config = 2;
    public const int Scenes = 4;
    public const int Inputs = 8;
    public const int Transitions = 16;
    public const int Filters = 32;
    public const int Outputs = 64;
    public const int SceneItems = 128;
    public const int MediaInputs = 256;
    public const int Vendors = 512;
    public const int Ui = 1024;

    /// <summary>High-volume: audio levels about every 50 ms. Only while a mixer is on screen.</summary>
    public const int InputVolumeMeters = 65536;
    public const int InputActiveStateChanged = 131072;
    public const int InputShowStateChanged = 262144;

    /// <summary>High-volume: every move/resize in OBS. Only while the arrange editor is open.</summary>
    public const int SceneItemTransformChanged = 524288;

    /// <summary>What Stream Studio 0.1 subscribed to.</summary>
    public const int Legacy = General | Config | Scenes | Inputs | Outputs | SceneItems;

    /// <summary>The always-on, low-volume set: everything Studio needs to stay in sync, without the high-volume events.</summary>
    public const int Default = Legacy | Filters | Ui;
}

/// <summary>What the connected OBS can do, from GetVersion. Empty when not connected.</summary>
public sealed record ObsCapabilities(string? ObsVersion, string? WebSocketVersion, int RpcVersion, IReadOnlySet<string> AvailableRequests, IReadOnlySet<string> SupportedImageFormats)
{
    public static ObsCapabilities None { get; } = new(null, null, 0, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    public bool Supports(string requestType) => AvailableRequests.Contains(requestType);

    /// <summary>True for the built-in engine only: it keeps scene items' own extras (scale filter, TikTok picture); her own OBS ignores them.</summary>
    public bool HasEngineSceneItemExtras => Supports("SetSceneItemExtras");

    /// <summary>"jpg" when OBS can make JPEG screenshots (smallest), else "jpeg", else "png", else null.</summary>
    public string? ScreenshotFormat =>
        SupportedImageFormats.Contains("jpg") ? "jpg" :
        SupportedImageFormats.Contains("jpeg") ? "jpeg" :
        SupportedImageFormats.Contains("png") ? "png" : null;

    public bool CanScreenshot => Supports("GetSourceScreenshot") && ScreenshotFormat is not null;

    public Version? ParsedObsVersion => ParseVersion(ObsVersion);

    public Version? ParsedWebSocketVersion => ParseVersion(WebSocketVersion);

    public bool ObsAtLeast(int major, int minor = 0) => ParsedObsVersion is { } v && (v.Major > major || (v.Major == major && v.Minor >= minor));

    public static ObsCapabilities FromGetVersion(JsonElement version)
    {
        var requests = new HashSet<string>(StringComparer.Ordinal);
        if (version.TryGetProperty("availableRequests", out var available) && available.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in available.EnumerateArray()) if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name) requests.Add(name);
        }

        var formats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (version.TryGetProperty("supportedImageFormats", out var supported) && supported.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in supported.EnumerateArray()) if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } format) formats.Add(format);
        }

        var rpc = version.TryGetProperty("rpcVersion", out var rpcElement) && rpcElement.TryGetInt32(out var parsed) ? parsed : 1;
        return new ObsCapabilities(ReadString(version, "obsVersion"), ReadString(version, "obsWebSocketVersion"), rpc, requests, formats);
    }

    /// <summary>Parses "29.1.3", "30.0.0-rc1" or "31.0.0-beta1" into a version (ignoring the suffix).</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = new List<int>(4);
        foreach (var piece in text.Trim().Split('.'))
        {
            var digits = new string(piece.TakeWhile(char.IsAsciiDigit).ToArray());
            if (digits.Length == 0 || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) break;
            parts.Add(number);
            if (parts.Count == 4 || digits.Length != piece.Length) break;
        }

        return parts.Count switch
        {
            0 => null,
            1 => new Version(parts[0], 0),
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
    }

    private static string? ReadString(JsonElement element, string property) => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// The live OBS connection for Studio features (scenes, sources, audio, preview). Implemented by the OBS controller,
/// so there is only ever one WebSocket to OBS. Requests throw <see cref="ObsException"/> when not connected,
/// <see cref="ObsRequestException"/> when OBS says no, and <see cref="TimeoutException"/> when it doesn't answer.
/// </summary>
public interface IObsConnection
{
    bool IsConnected { get; }

    /// <summary>Features of the connected OBS (from GetVersion). <see cref="ObsCapabilities.None"/> when disconnected.</summary>
    ObsCapabilities Capabilities { get; }

    /// <summary>Every OBS event, on a background thread. Listeners must be quick and must not throw.</summary>
    event EventHandler<ObsEvent>? EventReceived;

    /// <summary>Raised once per successful connection (after the first refresh), so listeners can reload everything.</summary>
    event EventHandler? Connected;

    /// <summary>Raised when a live connection ends.</summary>
    event EventHandler? Disconnected;

    Task<JsonElement> RequestAsync(string requestType, JsonObject? requestData = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ObsBatchResult>> RequestBatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default);
    /// <summary>
    /// A batch that runs inside one video frame (obs-websocket SerialFrame), so no frame is drawn halfway. Transports that
    /// can't say so run it as an ordinary batch.
    /// </summary>
    Task<IReadOnlyList<ObsBatchResult>> RequestBatchInOneFrameAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default) =>
        RequestBatchAsync(requests, haltOnFailure, cancellationToken);

    /// <summary>
    /// Asks OBS for extra (usually high-volume) events, e.g. <see cref="ObsEventSubscriptions.InputVolumeMeters"/>, until the
    /// lease is disposed. Leases are combined; OBS is re-identified only when the combined set changes.
    /// </summary>
    IDisposable LeaseEvents(int eventSubscriptions);

    /// <summary>
    /// Tries to connect once, the way the background auto-connect does: no "Connecting…" flash and no error while OBS
    /// is still starting. Never throws for connection problems.
    /// </summary>
    Task ConnectQuietlyAsync(CancellationToken cancellationToken = default);
}
