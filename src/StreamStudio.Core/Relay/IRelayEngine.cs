using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Relay;

public enum RelayPhase
{
    /// <summary>The relay isn't running (tools missing, or stopped).</summary>
    Stopped,

    /// <summary>Starting the local ingest server.</summary>
    Starting,

    /// <summary>Ready: waiting for OBS to start streaming to Stream Studio.</summary>
    WaitingForObs,

    /// <summary>OBS is sending; destinations are connecting or live.</summary>
    Live,

    /// <summary>The ingest server can't run (e.g. port in use). See <see cref="RelayStatus.Problem"/>.</summary>
    Error,
}

public enum DestinationPhase { Off, Waiting, Connecting, Live, Retrying, Stopped }

/// <param name="LastError">Plain-language, masked (e.g. "Stream key rejected — TikTok keys change every session").</param>
/// <param name="LastErrorDetail">The masked raw FFmpeg line behind <paramref name="LastError"/>, for "Copy diagnostics".</param>
/// <param name="PendingChanges">Settings or key changed since this destination started; applies next go-live or via Apply now.</param>
/// <param name="Secure">
/// While it runs: whether it sends over a secure connection. It keeps the server it started with until Apply now or the
/// next go-live, even when the saved server changes. Null while it isn't running.
/// </param>
public sealed record DestinationStatus(
    string Id,
    string DisplayName,
    DestinationKind Kind,
    DestinationMode Mode,
    DestinationPhase Phase,
    DateTimeOffset? LiveSince,
    double? BitrateKbps,
    double? Speed,
    int Attempt,
    DateTimeOffset? NextRetryAt,
    string? LastError,
    string? LastErrorDetail,
    bool PendingChanges,
    string? Encoder,
    bool? Secure = null);

/// <summary>What OBS is sending, from the MediaMTX API.</summary>
public sealed record IngestInfo(string? VideoCodec, int? Width, int? Height, string? AudioCodec, long InboundBytes);

/// <param name="Problem">Plain-language blocking problem (e.g. "Port 1935 is used by another program").</param>
/// <param name="Warnings">Plain-language non-blocking warnings (codec, encoder too slow, Twitch vertical, ...).</param>
public sealed record RelayStatus(
    RelayPhase Phase,
    DateTimeOffset? LiveSince,
    IngestInfo? Ingest,
    IReadOnlyList<DestinationStatus> Destinations,
    string? Problem,
    IReadOnlyList<string> Warnings)
{
    public static RelayStatus Initial { get; } = new(RelayPhase.Stopped, null, null, [], null, []);
}

/// <summary>Upload estimate for the current destination settings.</summary>
public sealed record BandwidthEstimate(int TotalKbps, int CopyDestinations, int VerticalDestinations, string Summary);

public sealed record EncoderInfo(string Encoder, string DisplayName, bool IsHardware, string? Warning);

/// <summary>
/// The built-in relay: MediaMTX ingest on 127.0.0.1 (OBS publishes once) and one FFmpeg per enabled destination.
/// Destinations start automatically when OBS starts publishing, using a snapshot of the settings and keys taken at
/// that moment, and stop when OBS stops. Also implements <see cref="IStreamRuntimeInfo"/>.
/// </summary>
public interface IRelayEngine : IStreamRuntimeInfo
{
    RelayStatus Status { get; }

    event EventHandler? StatusChanged;

    /// <summary>What OBS should use as Server, e.g. rtmp://127.0.0.1:1935.</summary>
    string ObsServerUrl { get; }

    /// <summary>What OBS should use as Stream Key (contains the publish key: never log or display it unmasked).</summary>
    string ObsStreamKey { get; }

    /// <summary>"Allow OBS on another PC": whether the relay listens on the home network, who can send, and what OBS on her other PC uses as Server.</summary>
    LanIngestStatus LanStatus => LanIngestStatus.Off;

    /// <summary>Starts (or restarts) the ingest server. Called automatically at startup once the tools are ready.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>Stops every destination and the ingest server.</summary>
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>Restarts one live destination with the current settings and key (e.g. a new TikTok key).</summary>
    Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default);

    /// <summary>Creates a new publish key and restarts the ingest server; OBS must be updated afterwards.</summary>
    Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default);

    Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default);

    BandwidthEstimate EstimateBandwidth(AppSettings settings);
}


