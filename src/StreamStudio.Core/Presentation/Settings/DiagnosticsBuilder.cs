using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.Settings;

public sealed record DiagnosticsSnapshot(
    string AppVersion,
    string WindowsVersion,
    ToolsStatus Tools,
    RelayStatus Relay,
    ObsStatus Obs,
    int ObsOverlayClients,
    int BrowserOverlayClients,
    AppSettings Settings,
    IReadOnlyList<string> RecentLogs);

public static class DiagnosticsBuilder
{
    public static string Build(DiagnosticsSnapshot snapshot, Func<string?, string> mask)
    {
        var lines = new List<string>
        {
            "Stream Studio diagnostics",
            $"App: {snapshot.AppVersion}",
            $"Windows: {snapshot.WindowsVersion}",
            $"Tools: {snapshot.Tools.State} MediaMTX={snapshot.Tools.MediaMtxVersion ?? "missing"} FFmpeg={snapshot.Tools.FfmpegVersion ?? "missing"} CustomFFmpeg={snapshot.Tools.UsingCustomFfmpeg}",
            $"Relay: {snapshot.Relay.Phase} Problem={snapshot.Relay.Problem ?? "none"}",
            $"OBS: {snapshot.Obs.State} Streaming={snapshot.Obs.Streaming} Error={snapshot.Obs.Error ?? "none"}",
            $"Overlay clients: OBS={snapshot.ObsOverlayClients} Browser={snapshot.BrowserOverlayClients}",
            $"Settings: Theme={snapshot.Settings.Theme}; FirstRunCompleted={snapshot.Settings.FirstRunCompleted}; IngestPort={snapshot.Settings.Relay.IngestPort}; AllowLan={snapshot.Settings.Relay.AllowLanIngest}; Encoder={snapshot.Settings.Relay.Encoder}; Vertical={snapshot.Settings.Relay.VerticalPreset}; ObsControl={snapshot.Settings.Obs.ControlStreaming}",
            "Destinations:",
        };

        foreach (var destination in snapshot.Settings.Destinations)
        {
            lines.Add($"- {destination.Id}: enabled={destination.Enabled}; kind={destination.Kind}; mode={destination.Mode}; server={destination.ServerUrl}; keyUpdatedAt={destination.KeyUpdatedAt:O}");
        }

        lines.Add("Relay destinations:");
        foreach (var destination in snapshot.Relay.Destinations)
        {
            lines.Add($"- {destination.Id}: {destination.Phase}; bitrate={destination.BitrateKbps}; pending={destination.PendingChanges}; error={destination.LastError}; detail={destination.LastErrorDetail}");
        }

        lines.Add("Recent logs:");
        lines.AddRange(snapshot.RecentLogs);
        return mask(string.Join(Environment.NewLine, lines));
    }
}
