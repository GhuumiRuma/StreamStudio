using System.Globalization;
using System.Text;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Platforms.Twitch.Chat;

namespace StreamStudio.Core.Presentation.Platforms;

/// <summary>
/// The words for her channel on each platform (0.11.0): her viewer count in the app and over her game, connecting
/// Twitch, and changing her stream title. Plain and short, like the rest of the app.
/// </summary>
public static class ChannelWords
{
    public const string ConnectTwitchAgain = "Your Twitch sign-in ran out or was taken back. Connect Twitch again: it only takes a few seconds.";
    public const string NotConnectedYet = "Twitch isn't connected yet.";
    public const string ClientIdNote = "Your Client ID isn't a password: it only says which app is asking. You never need the Client Secret.";
    public const string Starting = "Starting…";
    public const string SetUpIntro = "Twitch asks every app to have its own Client ID, so you register Stream Studio on Twitch's developer site once. It's free and takes about 2 minutes. You only do this once.";

    /// <summary>On the Connect Twitch page while Stream Studio's own Twitch app is the one she connects through: nothing to set up.</summary>
    public const string ConnectNote = "Press Connect Twitch, and Stream Studio gives you a code to approve on Twitch. There's nothing to set up first.";

    /// <summary>The fold-out for connecting through an app she registered on Twitch herself.</summary>
    public const string OwnAppSummary = "Advanced: use my own Twitch app instead";

    public const string OwnAppNote = "Most people don't need this. If you registered your own app on Twitch's developer site, paste its Client ID here and Stream Studio connects through your app instead.";

    /// <summary>She saved the Client ID of an app of her own.</summary>
    public const string OwnAppSaved = "Your app's Client ID is saved. Press Connect Twitch, and Stream Studio gives you a code to approve on Twitch.";

    public const string UseStreamStudioApp = "Use Stream Studio's app instead";
    public const string WhereItShows = "While you're live, your viewer count shows on Go Live, under your live status in the menu, and small at the top of the chat window over your game. Change your stream title on Go Live, whether you're live or not.";
    public const string WhatItCanDo = "Stream Studio asks Twitch for one permission, to manage your broadcast settings, so it can change your stream title. It changes only your title, and only when you press Update title. Seeing your viewer count needs no permission. Chat keeps working without any of this. If you turn on alerts, Twitch also asks you to let Stream Studio see the things those alerts are about, like your new followers or subs. It only ever reads them, and only for your own channel.";

    /// <summary>On the Connect Twitch page, beside the link to the full privacy notice.</summary>
    public const string PrivacyNote = "Your Twitch sign-in stays on this PC, locked so only your Windows account can read it, and it only goes to Twitch. Nothing about you is sent to the people who make Stream Studio.";

    public const string PrivacyLink = "Read the privacy notice";

    /// <summary>On the Twitch page, when her alerts need permissions she hasn't approved yet.</summary>
    public const string AlertsNeedApproval = "Your alerts need your OK on Twitch before Twitch sends them. Connect Twitch again to approve them; your connection keeps working meanwhile.";

    /// <summary>While she approves more permissions and stays connected.</summary>
    public const string ApprovingNote = "Approve the new code on Twitch. Your Twitch connection keeps working until you do.";
    public const string DisconnectProblem = "Stream Studio couldn't finish disconnecting Twitch. Try again in a moment.";

    /// <summary>After Disconnect Twitch: whether Twitch confirmed it took the sign-in back.</summary>
    public static string DisconnectedText(bool takenBack) => takenBack
        ? "Twitch is disconnected. Stream Studio deleted your sign-in from this PC, and Twitch took it back."
        : "Twitch is disconnected. Stream Studio deleted your sign-in from this PC, but couldn't reach Twitch to take it back, so it stops working by itself. You can also remove Stream Studio under Connections in your Twitch settings.";

    /// <summary>"1 viewer", "1,234 viewers".</summary>
    public static string Viewers(int count) =>
        count == 1 ? "1 viewer" : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, count):N0} viewers");

    /// <summary>Her viewer count in the app ("12 viewers on Twitch"), or null when there's nothing to show.</summary>
    public static string? ViewerLine(string platform, ViewerCount viewers)
    {
        ArgumentNullException.ThrowIfNull(viewers);
        return viewers.Kind switch
        {
            ViewerCountKind.Count => $"{Viewers(viewers.Viewers)} on {platform}",
            ViewerCountKind.Starting => $"{platform} viewers: {Starting}",
            ViewerCountKind.NotListed => $"{platform} doesn't show you live yet",
            ViewerCountKind.Unavailable => $"Can't get {platform} viewers right now",
            _ => null,
        };
    }

    /// <summary>What the app's viewer line explains when she points at it.</summary>
    public static string? ViewerHint(string platform, ViewerCount viewers)
    {
        ArgumentNullException.ThrowIfNull(viewers);
        return viewers.Kind switch
        {
            ViewerCountKind.Count => $"People watching you on {platform} right now. {platform} updates the number about once a minute.",
            ViewerCountKind.Starting => $"{platform} takes a minute or so to list a new stream. Your viewer count shows here when it does.",
            ViewerCountKind.NotListed => $"You're live, but {platform} doesn't list your stream. Check {platform} is turned on in Platforms, and that your stream key is right.",
            ViewerCountKind.Unavailable => $"Stream Studio couldn't ask {platform} for a while. It keeps trying.",
            _ => null,
        };
    }

    /// <summary>
    /// Her viewer count in the chat window over her game: small, and only a number or "Starting…". Null hides it (she
    /// isn't live, or nothing's connected). With more than one platform, each is named.
    /// </summary>
    public static string? ChatWindowText(IEnumerable<IChannelPlatform> platforms)
    {
        ArgumentNullException.ThrowIfNull(platforms);
        var shown = new List<(string Name, ViewerCount Viewers)>();
        foreach (var platform in platforms)
        {
            var status = platform.Status;
            if (!status.Connected) continue;
            if (status.Viewers.Kind is ViewerCountKind.Count or ViewerCountKind.Starting) shown.Add((platform.Name, status.Viewers));
        }

        if (shown.Count == 0) return null;
        if (shown.Count == 1) return Short(shown[0].Viewers, withWord: true);
        return string.Join(" · ", shown.Select(static s => $"{s.Name} {Short(s.Viewers, withWord: false)}"));
    }

    private static string Short(ViewerCount viewers, bool withWord) => viewers.Kind == ViewerCountKind.Starting ? Starting
        : withWord ? Viewers(viewers.Viewers)
        : viewers.Viewers.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>The small link in the app when the platform isn't connected ("Connect Twitch to see viewers"), or null when it is.</summary>
    public static string? ConnectLink(string platform, ChannelConnection connection) => connection switch
    {
        ChannelConnection.NotSetUp or ChannelConnection.NotConnected => $"Connect {platform} to see viewers",
        ChannelConnection.NeedsReconnect => $"Connect {platform} again to see viewers",
        ChannelConnection.Connecting => $"Finish connecting {platform}",
        _ => null,
    };

    /// <summary>The link to the page where she connects the platform, from the stream title box.</summary>
    public static string ConnectAction(string platform, ChannelConnection connection) => connection switch
    {
        ChannelConnection.NeedsReconnect => $"Connect {platform} again",
        ChannelConnection.Connecting => $"Finish connecting {platform}",
        _ => $"Connect {platform}",
    };

    /// <summary>The stream title box while the platform isn't connected.</summary>
    public static string TitleConnectLine(string platform, ChannelConnection connection) => connection switch
    {
        ChannelConnection.NeedsReconnect => TitleReadProblemText(platform, TitleProblem.SignInExpired),
        ChannelConnection.Connecting => $"Finish connecting {platform} to see and change your title here.",
        _ => TitleReadProblemText(platform, TitleProblem.NotConnected),
    };

    /// <summary>The line at the top of the Connect Twitch page.</summary>
    public static string ConnectionLine(TwitchAccountStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Connection switch
        {
            ChannelConnection.Connected => status.Login is { Length: > 0 } login ? $"Connected as {login}" : "Connected to Twitch",
            ChannelConnection.NeedsReconnect => ConnectTwitchAgain,
            ChannelConnection.Connecting => status.UserCode is null ? "Asking Twitch for a code…" : "Waiting for you to approve the code on Twitch…",
            _ => NotConnectedYet,
        };
    }

    /// <summary>Why connecting didn't work, and what to do. Null when nothing went wrong.</summary>
    public static string? ConnectProblemText(TwitchConnectProblem problem) => problem switch
    {
        TwitchConnectProblem.ClientIdFormat => "That doesn't look like a Client ID. It's a long line of small letters and numbers, under “Client ID” on your app's Manage page on Twitch.",
        TwitchConnectProblem.ClientIdRefused => "Twitch doesn't know that Client ID. Copy the Client ID (not the Client Secret) from your app's Manage page on Twitch, and paste it again.",
        TwitchConnectProblem.ConfidentialApp => "Your app on Twitch is set to “Confidential”, and this needs “Public”. Twitch can't change that later, so register a new app with Client Type “Public” and paste its Client ID.",
        TwitchConnectProblem.BuiltInRefused => "Twitch isn't accepting Stream Studio's app right now. Try again in a minute. If it keeps happening, check for a newer version of Stream Studio, or use your own app: open “Advanced” below.",
        TwitchConnectProblem.Denied => "Twitch says the code was declined. Press Connect Twitch to get a new code.",
        TwitchConnectProblem.DifferentAccount => "That code was approved on a different Twitch account, so Stream Studio kept the account it was already connected to. To use the other account, press Disconnect Twitch first, then connect again.",
        TwitchConnectProblem.Expired => "The code ran out before it was approved. Press Connect Twitch to get a new one.",
        TwitchConnectProblem.NoInternet => "Stream Studio couldn't reach Twitch. Check your internet, then try again.",
        TwitchConnectProblem.TwitchBusy => "Twitch is busy right now. Try again in a minute.",
        TwitchConnectProblem.TwitchSaidNo => "Twitch didn't accept the sign-in. Try again in a minute. If it keeps happening, register a new app on Twitch and paste its Client ID.",
        _ => null,
    };

    /// <summary>When she approves the code, from her clock: "The code works until 9:41 PM."</summary>
    public static string? CodeExpiryText(DateTimeOffset? expiresAt, TimeZoneInfo zone, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(culture);
        if (expiresAt is not { } at) return null;
        var local = TimeZoneInfo.ConvertTime(at, zone);
        return string.Create(culture, $"The code works until {local:t}.");
    }

    /// <summary>
    /// A note when the account she connected isn't the channel chat reads (the Twitch channel on the Chat overlay page).
    /// Null when they're the same, or chat isn't set to a channel.
    /// </summary>
    public static string? ChatChannelNote(string? login, string? chatChannel)
    {
        if (string.IsNullOrWhiteSpace(login)) return null;
        var chat = TwitchChatParser.ParseChannel(chatChannel);
        if (chat is null || string.Equals(chat, login.Trim(), StringComparison.OrdinalIgnoreCase)) return null;
        return $"You connected {login.Trim()}, but chat reads {chat}'s chat. If you meant to connect {chat}, press Disconnect Twitch and connect again signed in as {chat} on Twitch. To read your own chat instead, change “Twitch channel” on the Chat overlay page.";
    }

    /// <summary>
    /// A name to suggest for her app on Twitch: her channel's name and "Stream Studio". Twitch needs a name no other app
    /// has, so she can add a number if it's taken. "Twitch" is left out: Twitch may not allow it in an app's name.
    /// </summary>
    public static string SuggestedAppName(string? login, string? chatChannel)
    {
        var name = TwitchChatParser.ParseChannel(chatChannel) ?? TwitchNames.Login(login) ?? string.Empty;
        name = name.Replace("twitch", string.Empty, StringComparison.OrdinalIgnoreCase).Replace('_', ' ').Trim();
        if (name.Length > 25) name = name[..25].Trim();
        return name.Length == 0 ? "My Stream Studio" : name + " Stream Studio";
    }

    /// <summary>Under the title box: "12 / 140".</summary>
    public static string TitleCounter(string? title, int max) =>
        string.Create(CultureInfo.InvariantCulture, $"{TitleText.Length(title)} / {max}");

    public static string RightAwayNote(string platform) => $"Changes show on {platform} right away, whether you're live or not.";

    /// <summary>What happened when she pressed Update title.</summary>
    public static string TitleResultText(string platform, TitleResult result, int max)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Ok ? $"Updated on {platform} ✓" : TitleProblemText(platform, result.Problem, result.Detail, max);
    }

    /// <summary>Why her title couldn't be read or changed, in plain words.</summary>
    public static string TitleProblemText(string platform, TitleProblem problem, string? detail, int max) => problem switch
    {
        TitleProblem.NotConnected => $"Connect {platform} first, then you can change your title here.",
        TitleProblem.SignInExpired => $"Your {platform} sign-in ran out. Connect {platform} again, then try again.",
        TitleProblem.Empty => "Type a title first.",
        TitleProblem.TooLong => $"That's too long: {platform} takes up to {max} characters.",
        TitleProblem.Refused => string.IsNullOrWhiteSpace(detail) ? $"{platform} said no to that title." : $"{platform} said no to that title: “{detail}”",
        TitleProblem.Busy => $"{platform} is busy right now. Try again in a minute.",
        TitleProblem.NoInternet => $"Stream Studio couldn't reach {platform}. Check your internet, then try again.",
        TitleProblem.NoBroadcast => $"Choose a broadcast on the {platform} page first.",
        _ => string.Empty,
    };

    /// <summary>Why her current title couldn't be read (so it never says the platform "said no to that title").</summary>
    public static string TitleReadProblemText(string platform, TitleProblem problem) => problem switch
    {
        TitleProblem.None => string.Empty,
        TitleProblem.NotConnected => $"Connect {platform} to see and change your title here.",
        TitleProblem.SignInExpired => $"Your {platform} sign-in ran out. Connect {platform} again to see and change your title here.",
        TitleProblem.NoInternet => $"Stream Studio couldn't reach {platform} to get your title. Check your internet, then press Reload.",
        TitleProblem.Busy => $"{platform} is busy right now. Press Reload in a minute.",
        TitleProblem.NoBroadcast => $"Choose a broadcast on the {platform} page, then press Reload.",
        _ => $"{platform} didn't send your title this time. Press Reload in a minute.",
    };

    /// <summary>
    /// One short line for each platform she has turned on that Stream Studio can't show viewers or change the title for
    /// (TikTok doesn't let apps; custom ones aren't built). Platforms she hasn't turned on, and the
    /// ones that are built, get nothing.
    /// </summary>
    public static IReadOnlyList<string> OtherPlatformLines(IEnumerable<DestinationSettings>? destinations, IEnumerable<string> built)
    {
        ArgumentNullException.ThrowIfNull(built);
        var builtIds = new HashSet<string>(built, StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var destination in destinations ?? [])
        {
            if (destination is null || !destination.Enabled || builtIds.Contains(destination.Id)) continue;
            var line = destination.Kind switch
            {
                DestinationKind.TikTok => "TikTok doesn't let apps change your title or see viewers: set your TikTok title in TikTok LIVE Producer when you get today's key.",
                DestinationKind.YouTube => "YouTube: viewers and title aren't built into Stream Studio yet. Change your title in YouTube Studio.",
                DestinationKind.Kick => "Kick: viewers and title aren't built into Stream Studio yet. Change your title on Kick.",
                DestinationKind.Custom => $"{Plain(destination.DisplayName, "Custom")}: viewers and title aren't built into Stream Studio for this one.",
                _ => null,
            };
            if (line is not null) lines.Add(line);
        }

        return lines;
    }

    private static string Plain(string? text, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Trim()) plain.Append(char.IsControl(c) ? ' ' : c);
        var result = plain.ToString().Trim();
        return result.Length == 0 ? fallback : result.Length <= 40 ? result : result[..39].TrimEnd() + "…";
    }
}
