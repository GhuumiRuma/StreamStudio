namespace StreamStudio.Core.Obs;

public enum ObsConnectionState { Disconnected, Connecting, Connected, Failed }

/// <param name="Error">Plain-language reason for <see cref="ObsConnectionState.Failed"/> (e.g. "OBS isn't running", "Wrong password").</param>
/// <param name="StreamSettingsMatch">OBS streams to Stream Studio's ingest with the right key; null when unknown.</param>
/// <param name="OverlayInstalled">The overlay Browser Source exists in OBS; null when unknown.</param>
/// <param name="SimpleOutputMode">OBS output mode is Simple (recommended settings can be applied automatically); null when unknown.</param>
public sealed record ObsStatus(
    ObsConnectionState State,
    string? Error,
    string? ObsVersion,
    string? WebSocketVersion,
    bool Streaming,
    int? CanvasWidth,
    int? CanvasHeight,
    bool? StreamSettingsMatch,
    bool? OverlayInstalled,
    bool? SimpleOutputMode)
{
    public static ObsStatus Disconnected { get; } = new(ObsConnectionState.Disconnected, null, null, null, false, null, null, null, null, null);

    /// <summary>
    /// True when Stream Studio's built-in video engine is chosen (rather than her own OBS): the picture, scenes and
    /// stream come from Stream Studio itself, so OBS-specific advice (passwords, WebSocket settings) doesn't apply.
    /// </summary>
    public bool BuiltInEngine { get; init; }

    /// <summary>
    /// True when Stream Studio talks to OBS on another computer. OBS's stream settings include her stream key, so they're
    /// never read across the network there, and <see cref="StreamSettingsMatch"/> stays unknown (null).
    /// </summary>
    public bool OnAnotherComputer { get; init; }
}

public sealed record ObsSetupOptions(
    bool SetStreamSettings = true,
    bool AddOverlay = true,
    bool OverlayInAllScenes = false,
    bool EnableSoundMonitoring = true,
    bool ApplyRecommendedOutput = true);

public enum ObsSetupStepState { Pending, Running, Done, Skipped, Failed }

public sealed record ObsSetupStep(string Id, string Title, ObsSetupStepState State, string? Detail);

/// <param name="ManualSteps">Plain-language things the user still has to do by hand (e.g. Advanced output mode settings).</param>
public sealed record ObsSetupResult(bool Success, IReadOnlyList<ObsSetupStep> Steps, IReadOnlyList<string> ManualSteps);

/// <summary>Talks to OBS Studio through obs-websocket v5 (built into OBS 28+).</summary>
public interface IObsController
{
    ObsStatus Status { get; }

    event EventHandler? StatusChanged;

    /// <summary>Connects with the saved host/port/password (settings + secret store). Never throws for connection problems.</summary>
    Task<ObsStatus> ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Tries a connection without saving anything (for the connect form).</summary>
    Task<ObsStatus> TestConnectionAsync(string host, int port, string? password, CancellationToken cancellationToken = default);

    Task DisconnectAsync();

    Task StartStreamingAsync(CancellationToken cancellationToken = default);

    Task StopStreamingAsync(CancellationToken cancellationToken = default);

    /// <summary>"Set up OBS for me": backs up, then points OBS at Stream Studio and adds the overlay. Refuses while OBS is streaming.</summary>
    Task<ObsSetupResult> SetUpAsync(ObsSetupOptions options, IProgress<ObsSetupStep>? progress = null, CancellationToken cancellationToken = default);

    bool HasBackup { get; }

    /// <summary>Puts back the stream settings saved before the first setup.</summary>
    Task<bool> RestoreBackupAsync(CancellationToken cancellationToken = default);

    /// <summary>Re-reads stream settings, overlay presence, canvas size and output mode.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);
}
