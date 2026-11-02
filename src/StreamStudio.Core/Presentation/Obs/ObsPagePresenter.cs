using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Presentation.Obs;

public enum ObsPageChipKind { Neutral, Ok, Live, Busy, Warning, Error }

public sealed record ObsStatusLine(string Text, ObsPageChipKind Kind, string? Details);
public sealed record ObsChecklistRow(string Id, string Label, string Value, ObsPageChipKind Kind, string? Detail = null, bool CanFix = false);
public sealed record ObsStepView(string Id, string Title, string StateText, ObsPageChipKind Kind, string? Detail);
public sealed record ObsConnectionCardState(bool Connected, string Summary, bool PrimaryIsAccent, string PrimaryText, bool PasswordGuideOpen);
public sealed record ObsSetupActionState(string ButtonText, bool IsAccent, bool IsDone);
public sealed record ObsServerField(string Label, string Value);

public static class ObsPagePresenter
{
    public const string RecommendedOutputText = "CBR, 6000 kbps or less, keyframe every 2 s, AAC 160 kbps.";

    public static ObsStatusLine StatusLine(ObsStatus status) => status.State switch
    {
        ObsConnectionState.Connected when status.Streaming => new("Connected and streaming", ObsPageChipKind.Live, VersionDetails(status)),
        ObsConnectionState.Connected => new($"Connected to OBS {status.ObsVersion ?? ""}".TrimEnd(), ObsPageChipKind.Ok, VersionDetails(status)),
        ObsConnectionState.Connecting => new("Connecting…", ObsPageChipKind.Busy, null),
        ObsConnectionState.Failed => new(status.Error ?? "Couldn't connect to OBS.", ObsPageChipKind.Error, status.Error),
        _ when !string.IsNullOrWhiteSpace(status.Error) => new(status.Error!, ObsPageChipKind.Warning, null),
        _ => new("Not connected", ObsPageChipKind.Neutral, null),
    };

    public static IReadOnlyList<ObsChecklistRow> ChecklistRows(ObsStatus status, int overlayClients) =>
    [
        new("version", "OBS version", status.ObsVersion is null ? "—" : $"OBS {status.ObsVersion} / WebSocket {status.WebSocketVersion ?? "—"}", status.ObsVersion is null ? ObsPageChipKind.Neutral : ObsPageChipKind.Ok),
        new("streaming", "Streaming", status.Streaming ? "Yes" : "No", status.Streaming ? ObsPageChipKind.Live : ObsPageChipKind.Ok),
        MatchRow(status.StreamSettingsMatch, status.OnAnotherComputer && status.State == ObsConnectionState.Connected),
        OverlayRow(status.OverlayInstalled, overlayClients),
        CanvasRow(status.CanvasWidth, status.CanvasHeight),
        OutputModeRow(status.SimpleOutputMode),
    ];

    public static IReadOnlyList<ObsStepView> SetupSteps(IEnumerable<ObsSetupStep> steps) =>
        steps.Select(step => new ObsStepView(step.Id, step.Title, StepStateText(step.State), StepKind(step.State), step.Detail)).ToArray();

    public static ObsConnectionCardState ConnectionCard(ObsStatus status, string host, int port, bool hasSavedPassword)
    {
        var connected = status.State == ObsConnectionState.Connected;
        return new ObsConnectionCardState(
            connected,
            connected ? ConnectedSummary(status, host, port) : Guidance(status.State, status.Error),
            !connected,
            connected ? "Reconnect" : "Connect",
            !connected && !hasSavedPassword);
    }

    public static ObsSetupActionState SetupAction(ObsStatus status, IEnumerable<ObsSetupStep> setupSteps)
    {
        var done = IsSetupDone(status, setupSteps);
        return new ObsSetupActionState(done ? "Run setup again" : "Set up OBS for me", !done, done);
    }

    public static bool IsSetupDone(ObsStatus status, IEnumerable<ObsSetupStep> setupSteps)
    {
        var steps = setupSteps.ToArray();
        return steps.Length > 0 && steps.All(step => step.State == ObsSetupStepState.Done || step.State == ObsSetupStepState.Skipped)
            || (status.StreamSettingsMatch == true || status.OnAnotherComputer && status.StreamSettingsMatch is null) && status.OverlayInstalled == true;
    }

    public static bool CanRunSetup(ObsStatus status) => status.State == ObsConnectionState.Connected && !status.Streaming;

    public static string SetupDisabledReason(ObsStatus status) => status.State == ObsConnectionState.Connected && status.Streaming
        ? "Stop streaming in OBS first."
        : status.State == ObsConnectionState.Connected ? string.Empty : "Connect to OBS first.";

    public static IReadOnlyList<string> ManualSteps(string server, string keyLabel, string overlayLabel) =>
    [
        $"OBS → Settings → Stream: Service Custom…, Server {server}, Stream Key {keyLabel}.",
        $"OBS → Settings → Output: {RecommendedOutputText} Every platform gets this same video, and Twitch needs these settings.",
        $"Add a Browser source named \"Stream Studio Overlay\": URL {overlayLabel}, width 1920, height 1080, and tick Control audio via OBS.",
        "Put the overlay at the top of your scene and click Start Streaming.",
    ];

    public static string ConnectedSummary(ObsStatus status, string host, int port)
    {
        var version = string.IsNullOrWhiteSpace(status.ObsVersion) ? "OBS" : $"OBS {status.ObsVersion}";
        return IsLocalHost(host)
            ? $"Connected to {version} on this PC"
            : $"Connected to {version} on {host}:{port}";
    }

    public static string Guidance(ObsConnectionState state, string? error = null) => state switch
    {
        ObsConnectionState.Connected => "OBS is connected. You can set it up automatically now.",
        ObsConnectionState.Connecting => "Trying to reach OBS…",
        ObsConnectionState.Failed when error?.Contains("needs a WebSocket password", StringComparison.OrdinalIgnoreCase) == true => "OBS needs its password. Copy it from OBS: Tools → WebSocket Server Settings → Show Connect Info, then paste it here.",
        ObsConnectionState.Failed when error?.Contains("password", StringComparison.OrdinalIgnoreCase) == true => "The password did not match. Copy it again from OBS: Tools → WebSocket Server Settings → Show Connect Info.",
        ObsConnectionState.Failed => "Open OBS, turn on its WebSocket server, then try Connect again.",
        _ => "Open OBS, then paste the WebSocket password here.",
    };

    public static bool IsSixteenByNine(int? width, int? height)
    {
        if (width is null || height is null || width <= 0 || height <= 0) return false;
        return Math.Abs(width.Value * 9 - height.Value * 16) <= Math.Max(16, width.Value / 100);
    }

    private static bool IsLocalHost(string host) => string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the stream row says when OBS is on another computer (its stream settings are never read there).</summary>
    public const string RemoteStreamRowDetail = "Stream Studio doesn't read OBS's stream settings from another PC, because they include your stream key. Check them in OBS on that PC: Settings → Stream.";

    public const string SetupIntroThisPc = "We'll save your current OBS stream settings first, so you can undo this.";

    /// <summary>What the setup card says before it changes OBS. OBS on another PC isn't backed up: its stream settings include her stream key.</summary>
    public static string SetupIntro(bool onAnotherComputer) => onAnotherComputer ? ObsController.RemoteBackupSkipped : SetupIntroThisPc;

    /// <summary>Why setup can't send the picture of OBS on another PC here yet, or null.</summary>
    public static string? OtherPcSetupProblem(ObsStatus status, bool otherPcAllowed) =>
        status.OnAnotherComputer && !otherPcAllowed ? ObsController.TurnOnLanFirst : null;

    /// <summary>
    /// The Server values to copy into OBS: this PC's for OBS here, and the home-network one for OBS on another PC (only
    /// while Stream Studio lets that PC in). OBS on another PC never gets this PC's own address, which wouldn't reach here.
    /// </summary>
    public static IReadOnlyList<ObsServerField> ServerFields(bool onAnotherComputer, string thisPcServer, LanIngestStatus otherPc)
    {
        var fields = new List<ObsServerField>(2);
        if (!onAnotherComputer)
        {
            fields.Add(new("Server", thisPcServer));
        }

        if (otherPc is { Listening: true, ServerUrl: { } server })
        {
            fields.Add(new(onAnotherComputer ? "Server" : "Server for OBS on another PC", server));
        }

        return fields;
    }

    private static ObsChecklistRow MatchRow(bool? matches, bool onAnotherComputer) => matches switch
    {
        true => new("stream", "OBS sends to Stream Studio", "Ready", ObsPageChipKind.Ok),
        false => new("stream", "OBS sends to Stream Studio", "Needs a fix", ObsPageChipKind.Warning, "OBS is set to stream somewhere else.", true),
        _ when onAnotherComputer => new("stream", "OBS sends to Stream Studio", "Check on that PC", ObsPageChipKind.Neutral, RemoteStreamRowDetail),
        _ => new("stream", "OBS sends to Stream Studio", "—", ObsPageChipKind.Neutral),
    };

    private static ObsChecklistRow OverlayRow(bool? installed, int clients) => installed switch
    {
        true when clients > 0 => new("overlay", "Overlay is in OBS", $"Installed, loaded now ({clients})", ObsPageChipKind.Ok),
        true => new("overlay", "Overlay is in OBS", "Installed, not loaded right now", ObsPageChipKind.Warning, "Open the scene that contains the overlay."),
        false => new("overlay", "Overlay is in OBS", "Missing", ObsPageChipKind.Warning, "Run setup to add the Browser Source."),
        _ => new("overlay", "Overlay is in OBS", "—", ObsPageChipKind.Neutral),
    };

    private static ObsChecklistRow CanvasRow(int? width, int? height)
    {
        if (width is null || height is null) return new("canvas", "Canvas size", "—", ObsPageChipKind.Neutral);
        var text = $"{width}×{height}";
        return IsSixteenByNine(width, height)
            ? new("canvas", "Canvas size", text, ObsPageChipKind.Ok)
            : new("canvas", "Canvas size", text, ObsPageChipKind.Warning, "Stickers and the vertical crop assume a 16:9 canvas like 1920×1080.");
    }

    private static ObsChecklistRow OutputModeRow(bool? simple) => simple switch
    {
        true => new("output", "Output mode", "Simple", ObsPageChipKind.Ok),
        false => new("output", "Output mode", "Advanced", ObsPageChipKind.Warning, "Use the manual output settings below."),
        _ => new("output", "Output mode", "—", ObsPageChipKind.Neutral),
    };

    private static string StepStateText(ObsSetupStepState state) => state switch
    {
        ObsSetupStepState.Pending => "Pending",
        ObsSetupStepState.Running => "Running",
        ObsSetupStepState.Done => "Done ✓",
        ObsSetupStepState.Skipped => "Skipped",
        ObsSetupStepState.Failed => "Failed ✗",
        _ => state.ToString(),
    };

    private static ObsPageChipKind StepKind(ObsSetupStepState state) => state switch
    {
        ObsSetupStepState.Running => ObsPageChipKind.Busy,
        ObsSetupStepState.Done => ObsPageChipKind.Ok,
        ObsSetupStepState.Skipped => ObsPageChipKind.Neutral,
        ObsSetupStepState.Failed => ObsPageChipKind.Error,
        _ => ObsPageChipKind.Neutral,
    };

    private static string? VersionDetails(ObsStatus status) => status.WebSocketVersion is null ? null : $"WebSocket {status.WebSocketVersion}";
}


