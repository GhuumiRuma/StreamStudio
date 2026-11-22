using StreamStudio.Core.Alerts;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Alerts;

/// <summary>How a status chip looks on the Alerts page.</summary>
public enum AlertsChip { Neutral, Busy, Ok, Warning }

/// <summary>The Alerts page's words (0.12.0): plain, short, and never jargon.</summary>
public static class AlertsWords
{
    public const string DoubleUpNote =
        "Using Streamlabs or StreamElements alerts too? Turn those off, or your viewers get every alert twice.";

    public const string ListenNote =
        "Twitch doesn't replay what happened while Stream Studio wasn't listening, so anything before you go live isn't played.";

    public const string TipsNote =
        "Tips and donations through Streamlabs or StreamElements aren't Twitch events, so they aren't here. Twitch charity donations are.";

    public const string PopupWhereNote =
        "If you also stream to TikTok, popups in the middle show there too. To keep them off TikTok, put them top left or top right.";

    /// <summary>The one line under "Alerts" that says what's happening now.</summary>
    public static string StatusLine(AlertsStatus status, AlertSettings? alerts)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Listening switch
        {
            AlertsListening.Off when alerts is { Enabled: true } => "Every kind of alert is off. Turn on the ones you want below.",
            AlertsListening.Off => "Alerts are off. Turn them on to play a sound when someone follows, subscribes, cheers or raids.",
            AlertsListening.NotConnected => "Connect Twitch so Stream Studio can hear about your follows, subs and more.",
            AlertsListening.Checking => "Checking your Twitch connection…",
            AlertsListening.NeedsApproval => "Twitch needs your OK before it sends these alerts. Connect Twitch again to approve them.",
            AlertsListening.WaitingForLive => "Ready. Alerts start when you go live on Twitch.",
            AlertsListening.Connecting => "Connecting to Twitch…",
            AlertsListening.Listening => "Listening for alerts on Twitch.",
            AlertsListening.Reconnecting => "Lost the connection to Twitch. Trying again by itself…",
            AlertsListening.Refused => "Twitch didn't allow these alerts. Connect Twitch again to approve them, then try again.",
            _ => string.Empty,
        };
    }

    public static (AlertsChip Kind, string Text) Chip(AlertsStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Listening switch
        {
            AlertsListening.Listening => (AlertsChip.Ok, "Listening"),
            AlertsListening.Connecting or AlertsListening.Checking => (AlertsChip.Busy, "Connecting"),
            AlertsListening.Reconnecting => (AlertsChip.Warning, "Reconnecting"),
            AlertsListening.NotConnected => (AlertsChip.Warning, "Twitch not connected"),
            AlertsListening.NeedsApproval or AlertsListening.Refused => (AlertsChip.Warning, "Needs your OK"),
            AlertsListening.WaitingForLive => (AlertsChip.Neutral, "Waiting for live"),
            _ => (AlertsChip.Neutral, "Off"),
        };
    }

    /// <summary>What she approves when she connects Twitch again, or null when nothing is missing.</summary>
    public static string? MissingText(IReadOnlyList<string> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);
        if (missing.Count == 0) return null;
        return "When you connect again, Twitch asks you to let Stream Studio " + List(missing.Select(TwitchScopes.Words).ToArray()) + ".";
    }

    /// <summary>The kinds Twitch refused or stopped sending, or null when there are none.</summary>
    public static string? RefusedText(IReadOnlyList<AlertKind> refused)
    {
        ArgumentNullException.ThrowIfNull(refused);
        if (refused.Count == 0) return null;
        return "Twitch isn't sending: " + List(refused.Select(kind => AlertCatalog.Of(kind).Name.ToLowerInvariant()).ToArray()) + ".";
    }

    /// <summary>What happened when she pressed Send test alert, or null when it's on its way.</summary>
    public static string? TestResult(AlertAddResult result) => result switch
    {
        AlertAddResult.Queued => null,
        AlertAddResult.NothingToShow => "Pick a sound or turn on the popup first.",
        AlertAddResult.TooMany => "Too many alerts are waiting. Clear them, then try again.",
        _ => "That test alert couldn't play.",
    };

    /// <summary>What's on stream now and what's waiting.</summary>
    public static string QueueLine(AlertQueueStatus queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        var playing = queue.Playing is { } now ? "Playing: " + now.Text : "Nothing playing right now.";
        var waiting = queue.Waiting switch
        {
            0 => string.Empty,
            1 => " 1 alert waiting.",
            var n => $" {n} alerts waiting.",
        };
        var paused = queue.Paused ? " Paused: new alerts wait until you resume." : string.Empty;
        return playing + waiting + paused;
    }

    /// <summary>Alerts skipped because too many came in at once, or null when none were.</summary>
    public static string? SkippedText(int skipped) => skipped switch
    {
        <= 0 => null,
        1 => "1 alert was skipped because too many came in at once (like a flood of follows).",
        _ => $"{skipped} alerts were skipped because too many came in at once (like a flood of follows).",
    };

    /// <summary>The hint under a kind's words: what can go in braces.</summary>
    public static string WordsHint(AlertKind kind) => "You can use " + AlertCatalog.Of(kind).Words + ".";

    /// <summary>
    /// What a kind's card says while it has no sound: Stream Studio comes without alert sounds, so each kind starts
    /// silent. Null when the kind is off or already has one.
    /// </summary>
    public static string? NoSoundHint(AlertRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!rule.Enabled || rule.SoundMediaId is not null) return null;
        return rule.ShowPopup
            ? "No sound yet, so viewers only see the popup. Pick one from the list, or choose or record a new one below."
            : "No sound and no popup, so nothing happens when this one comes in. Pick a sound, or turn on the popup.";
    }

    /// <summary>The hint next to "Seconds on stream": a sound still playing when the time is up is stopped.</summary>
    public const string SecondsHint = "A sound that's longer than this is stopped when the time is up.";

    /// <summary>"a", "a and b", "a, b and c".</summary>
    private static string List(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };
}
