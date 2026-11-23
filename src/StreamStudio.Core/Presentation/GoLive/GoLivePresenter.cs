using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.GoLive;

public enum PreflightState { Ok, Info, Warning, Error }

public sealed record PreflightItem(string Id, PreflightState State, string Text, string? ActionText = null, string? ActionRoute = null);

public sealed record DestinationPasteResult(string? Server, string? Key, IReadOnlyList<string> Warnings);

/// <summary>The line under the upload estimate saying what re-encodes the vertical video.</summary>
/// <param name="IsWarning">Show it as a warning (yellow) rather than a plain note.</param>
public sealed record VerticalEncoderNote(string Text, bool IsWarning);

public static class GoLivePresenter
{
    public static ConfirmView ConfirmGoLive(bool builtIn) => new(
        "Go live?",
        builtIn ? "Everyone watching your turned-on platforms will see your stream right away." : "Your turned-on platforms will start showing what OBS sends right away.",
        "Go live");

    public static ConfirmView ConfirmStop(bool builtIn) => new(
        "Stop streaming?",
        builtIn ? "Your platforms will go offline." : "Stop streaming in OBS? Your platforms will go offline.",
        "Stop streaming");

    public static ConfirmView ConfirmNewKey(bool builtIn) => new(
        builtIn ? "Make a new link key?" : "Regenerate the OBS stream key?",
        builtIn ? "Anything using the old one stops working until you update it." : "OBS must be updated afterwards.",
        builtIn ? "Make a new key" : "Regenerate key");

    public static readonly string[] DestinationOrder =
    [
        DestinationSettings.TwitchId,
        DestinationSettings.TikTokId,
        DestinationSettings.YouTubeId,
        DestinationSettings.KickId,
        DestinationSettings.Custom1Id,
        DestinationSettings.Custom2Id,
    ];

    /// <param name="builtInEngine">Stream Studio makes the picture itself, so a ready relay is simply ready, not waiting for OBS.</param>
    public static string StatusHeader(RelayStatus status, TimeProvider timeProvider, bool builtInEngine = false)
    {
        return status.Phase switch
        {
            RelayPhase.Starting => "Getting ready",
            RelayPhase.WaitingForObs => builtInEngine ? "Ready to go live" : "Waiting for OBS",
            RelayPhase.Live when LiveCount(status) == 0 && EnabledLikeCount(status) > 0 => $"Reconnecting to {EnabledLikeCount(status)} platform{(EnabledLikeCount(status) == 1 ? string.Empty : "s")}…",
            RelayPhase.Live => $"Live on {LiveCount(status)} of {Math.Max(EnabledLikeCount(status), LiveCount(status))}",
            RelayPhase.Error => string.IsNullOrWhiteSpace(status.Problem) ? "Needs attention" : "Needs attention — " + status.Problem,
            _ => "Offline",
        };
    }

    public static string DestinationChip(DestinationSettings destination, DestinationStatus? status, TimeProvider timeProvider, bool builtInEngine = false)
    {
        if (!destination.Enabled)
        {
            return "Off";
        }

        var waiting = builtInEngine ? "Ready" : "Waiting for OBS";
        if (status is null)
        {
            return waiting;
        }

        return status.Phase switch
        {
            DestinationPhase.Live => "Live" + FormatSince(status.LiveSince, timeProvider, " · ") + FormatMbps(status.BitrateKbps),
            DestinationPhase.Connecting => "Connecting",
            DestinationPhase.Retrying => "Retrying" + RetrySuffix(status.NextRetryAt, timeProvider),
            DestinationPhase.Waiting => waiting,
            DestinationPhase.Stopped => "Stopped",
            _ => "Off",
        };
    }

    public static string TikTokKeyAge(DateTimeOffset? updatedAt, DateTimeOffset now, RelayStatus? relay = null, DestinationStatus? tiktokStatus = null)
    {
        if (updatedAt is null)
        {
            return "Paste today's TikTok key before you go live.";
        }

        var age = now - updatedAt.Value;
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        var label = age.TotalMinutes < 1
            ? "Updated just now"
            : age.TotalHours < 1
                ? $"Updated {(int)age.TotalMinutes} min ago"
                : age.TotalHours < 24
                    ? $"Updated {(int)age.TotalHours} hr ago"
                    : $"Updated {(int)age.TotalDays} day{((int)age.TotalDays == 1 ? string.Empty : "s")} ago";

        var suffix = relay?.Phase == RelayPhase.Live && tiktokStatus?.PendingChanges != true && updatedAt <= relay.LiveSince
            ? "in use now"
            : "used next time you go live";

        return age <= TimeSpan.FromHours(12)
            ? label + " ✓ · " + suffix
            : label + " ⚠ · TikTok keys usually change every stream";
    }

    public static string LiveDuration(RelayStatus status, TimeProvider timeProvider) => FormatSince(status.LiveSince, timeProvider, prefix: string.Empty);

    /// <summary>
    /// What re-encodes the vertical video: the graphics card is simply a note; the processor gets the stutter advice,
    /// and it's a warning only when the relay has one (it fell back to the processor) or checking failed.
    /// </summary>
    /// <param name="detectionError">Why the last check failed, or null when it worked (or hasn't finished).</param>
    public static VerticalEncoderNote DescribeVerticalEncoder(EncoderInfo? encoder, string? detectionError)
    {
        if (!string.IsNullOrWhiteSpace(detectionError))
        {
            return new VerticalEncoderNote(detectionError, true);
        }

        if (encoder is null)
        {
            return new VerticalEncoderNote("Checking the best encoder for vertical video…", false);
        }

        if (!string.IsNullOrWhiteSpace(encoder.Warning))
        {
            return new VerticalEncoderNote(encoder.Warning, true);
        }

        return encoder.IsHardware
            ? new VerticalEncoderNote($"TikTok's vertical video is re-encoded on your {encoder.DisplayName}.", false)
            : new VerticalEncoderNote("TikTok's vertical video is re-encoded on your computer's processor. If your stream stutters, switch TikTok to Landscape.", false);
    }

    public static DestinationPasteResult SplitPaste(string pasted, string? currentServer)
    {
        var parts = DestinationUrl.SplitPasted(pasted, currentServer);
        return new DestinationPasteResult(parts.Server, parts.Key, parts.Warnings);
    }

    public static IReadOnlyList<PreflightItem> BuildChecklist(
        AppSettings settings,
        ToolsStatus tools,
        RelayStatus relay,
        ObsStatus obs,
        bool overlayConnected,
        Func<string, string?> getKey,
        DateTimeOffset now,
        IReadOnlyList<PreflightItem>? chatItems = null)
    {
        var items = new List<PreflightItem>();
        items.Add(tools.State == ToolsState.Ready
            ? new PreflightItem("tools", PreflightState.Ok, "Streaming tools are ready.")
            : new PreflightItem("tools", tools.State == ToolsState.Failed ? PreflightState.Error : PreflightState.Warning, tools.Error ?? "Install the streaming tools (one-time download, about 140 MB).", "Install", "/welcome?step=tools"));

        var enabled = settings.Destinations.Where(d => d.Enabled).ToList();
        var valid = enabled.Where(d => DestinationUrl.Build(d.ServerUrl, getKey(d.Id), d).Success).ToList();
        items.Add(valid.Count > 0
            ? new PreflightItem("platforms", PreflightState.Ok, $"{valid.Count} platform{(valid.Count == 1 ? string.Empty : "s")} ready.")
            : new PreflightItem("platforms", PreflightState.Error, "Turn on at least one platform and paste its stream key."));

        var tiktok = settings.Destinations.FirstOrDefault(d => d.Id == DestinationSettings.TikTokId && d.Enabled);
        if (tiktok is not null)
        {
            var fresh = tiktok.KeyUpdatedAt is not null && now - tiktok.KeyUpdatedAt.Value <= TimeSpan.FromHours(12);
            items.Add(fresh
                ? new PreflightItem("tiktok-key", PreflightState.Ok, "TikTok key was updated today.")
                : new PreflightItem("tiktok-key", PreflightState.Warning, "Paste today's TikTok key before you go live."));
        }

        // Where Twitch chat shows on stream (see ChatOnStreamPresenter.GoLiveItems).
        if (chatItems is not null)
        {
            items.AddRange(chatItems);
        }

        if (obs.BuiltInEngine)
        {
            AddBuiltInEngineItems(items, tools, relay, obs, overlayConnected);
            foreach (var warning in relay.Warnings)
            {
                items.Add(new PreflightItem("relay-warning", PreflightState.Warning, warning));
            }

            return items;
        }

        items.Add(obs.State == ObsConnectionState.Connected
            ? new PreflightItem("obs-connected", PreflightState.Ok, "OBS remote control is connected.")
            : new PreflightItem("obs-connected", PreflightState.Info, "Remote control is off: connect OBS to start and stop from here (optional).", "Connect OBS", "/obs"));

        items.Add(relay.Phase == RelayPhase.Live || relay.Ingest is not null
            ? new PreflightItem("obs-settings", PreflightState.Ok, "OBS is sending video to Stream Studio.")
            : obs.StreamSettingsMatch == true
            ? new PreflightItem("obs-settings", PreflightState.Ok, "OBS streams to Stream Studio.")
            : obs.OnAnotherComputer && !settings.Relay.AllowLanIngest
            ? new PreflightItem("obs-settings", PreflightState.Warning, "OBS is on another PC. Turn on “Allow OBS on another PC” so it can send its picture here.", "Settings", "/settings")
            : obs.OnAnotherComputer && obs.StreamSettingsMatch is null
            // Her stream settings are never read from OBS on another PC (they include her stream key), so this can't be checked.
            ? new PreflightItem("obs-settings", PreflightState.Info, "OBS is on another PC: run OBS setup once, or check Settings → Stream in OBS on that PC.", "OBS setup", "/obs")
            : new PreflightItem("obs-settings", PreflightState.Warning, "Point OBS at Stream Studio before going live.", "OBS setup", "/obs"));

        items.Add(overlayConnected || obs.OverlayInstalled == true
            ? new PreflightItem("overlay", PreflightState.Ok, "Overlay is loaded in OBS.")
            : new PreflightItem("overlay", PreflightState.Warning, "Add the overlay Browser Source in OBS.", "OBS setup", "/obs"));

        foreach (var warning in relay.Warnings)
        {
            items.Add(new PreflightItem("relay-warning", PreflightState.Warning, warning));
        }

        return items;
    }

    public static string? DisabledReason(AppSettings settings, ToolsStatus tools, Func<string, string?> getKey)
    {
        if (tools.State != ToolsState.Ready)
        {
            return "Install the streaming tools first.";
        }

        if (settings.UsesBuiltInEngine() && tools.EngineState != ToolsState.Ready)
        {
            return tools.EngineState == ToolsState.Installing ? "Wait for the video engine to finish downloading." : "Download the video engine first.";
        }

        var anyReady = settings.Destinations.Any(d => d.Enabled && DestinationUrl.Build(d.ServerUrl, getKey(d.Id), d).Success);
        return anyReady ? null : "Turn on a platform and paste its stream key first.";
    }

    /// <summary>
    /// The checklist rows about the picture when Stream Studio makes it itself: the engine is downloaded and running,
    /// and the overlay is in the scenes. Nothing about pointing OBS at Stream Studio, which the engine always does.
    /// </summary>
    private static void AddBuiltInEngineItems(List<PreflightItem> items, ToolsStatus tools, RelayStatus relay, ObsStatus obs, bool overlayConnected)
    {
        if (tools.EngineState != ToolsState.Ready)
        {
            items.Add(tools.EngineState switch
            {
                ToolsState.Installing => new PreflightItem("engine", PreflightState.Info, "Downloading the video engine…"),
                ToolsState.Failed => new PreflightItem("engine", PreflightState.Error, tools.EngineError ?? "The video engine couldn't be downloaded.", "Try again", "/welcome?step=tools"),
                _ => new PreflightItem("engine", PreflightState.Warning, "Download the video engine (one-time download, about 180 MB).", "Download", "/welcome?step=tools"),
            });
        }
        else
        {
            items.Add(obs.State == ObsConnectionState.Connected
                ? new PreflightItem("engine", PreflightState.Ok, relay.Phase == RelayPhase.Live || relay.Ingest is not null ? "The video engine is sending your picture." : "The video engine is ready.")
                : new PreflightItem("engine", obs.State == ObsConnectionState.Failed ? PreflightState.Error : PreflightState.Info, obs.Error ?? "Starting the video engine…"));
        }

        items.Add(overlayConnected || obs.OverlayInstalled == true
            ? new PreflightItem("overlay", PreflightState.Ok, "Overlay is in your scene.")
            : new PreflightItem("overlay", PreflightState.Warning, "Add the Stream Studio overlay to your scene.", "Open Studio", "/studio"));
    }

    private static int LiveCount(RelayStatus status) => status.Destinations.Count(d => d.Phase == DestinationPhase.Live);

    private static int EnabledLikeCount(RelayStatus status) => status.Destinations.Count(d => d.Phase is not DestinationPhase.Off and not DestinationPhase.Stopped);

    private static string FormatSince(DateTimeOffset? since, TimeProvider timeProvider, string prefix)
    {
        if (since is null)
        {
            return string.Empty;
        }

        var elapsed = timeProvider.GetUtcNow() - since.Value;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return prefix + (elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes}:{elapsed.Seconds:00}");
    }

    private static string FormatMbps(double? bitrateKbps) => bitrateKbps is > 0 ? $" · {bitrateKbps.Value / 1000:0.0} Mbps" : string.Empty;

    private static string RetrySuffix(DateTimeOffset? nextRetryAt, TimeProvider timeProvider)
    {
        if (nextRetryAt is null)
        {
            return string.Empty;
        }

        var seconds = Math.Max(0, (int)Math.Ceiling((nextRetryAt.Value - timeProvider.GetUtcNow()).TotalSeconds));
        return $" in {seconds} s";
    }
}
