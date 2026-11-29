using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Presentation.Chat;

/// <summary>A note about a platform she streams to whose chat can't show in Stream Studio.</summary>
/// <param name="Id">The Go Live destination it's about; dismissing the note remembers this.</param>
public sealed record ChatNote(string Id, string Text);

/// <summary>How one platform's chat is doing: a short state for the chip, and what's wrong (if anything).</summary>
public sealed record ChatSourceView(ChatPlatform Platform, string PlatformName, string State, StudioTone Tone, string? Problem)
{
    /// <summary>What a screen reader says for the chip, e.g. "Twitch chat: connected".</summary>
    public string Spoken => $"{PlatformName} chat: {State.ToLowerInvariant()}";
}

/// <summary>What shows instead of messages when there are none.</summary>
/// <param name="OffersSetup">Show a button to the Chat page, where the channel name goes.</param>
public sealed record ChatPanelEmpty(string Title, string Text, bool OffersSetup);

/// <summary>A badge next to a name in chat (streamer, moderator, VIP, subscriber).</summary>
/// <param name="Kind">For its colour: streamer, mod, vip or sub.</param>
/// <param name="Label">The short text on the badge.</param>
/// <param name="Spoken">What a screen reader says instead of <paramref name="Label"/>.</param>
public sealed record ChatBadgeView(string Kind, string Label, string Spoken);

/// <summary>The words and choices of the chat panel on the Studio page, and the Chat page's connection chip.</summary>
public static class ChatPanelPresenter
{
    /// <summary>The note for TikTok. TikTok has no official way for apps to read LIVE comments.</summary>
    public const string TikTokNote = "TikTok comments can't show here, because TikTok doesn't let apps read them yet. You can read them in the TikTok app.";

    // Shared, since every message shown asks again.
    private static readonly ChatBadgeView StreamerBadge = new("streamer", "STREAMER", "streamer");
    private static readonly ChatBadgeView ModeratorBadge = new("mod", "MOD", "moderator");
    private static readonly ChatBadgeView VipBadge = new("vip", "VIP", "VIP");
    private static readonly ChatBadgeView SubscriberBadge = new("sub", "SUB", "subscriber");

    /// <summary>
    /// One note for each platform she streams to (turned on in Go Live) whose chat Stream Studio doesn't read, in the
    /// Go Live order, without the ones she dismissed. Notes are for her only; they never show on stream.
    /// </summary>
    public static IReadOnlyList<ChatNote> Notes(AppSettings settings, IReadOnlyList<ChatSourceStatus> sources)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(sources);
        var read = sources.Select(s => s.Platform).ToHashSet();
        var dismissed = new HashSet<string>(settings.ChatPanel?.DismissedNotes ?? [], StringComparer.Ordinal);
        var notes = new List<ChatNote>();
        foreach (var destination in (settings.Destinations ?? []).Where(d => d.Enabled).OrderBy(Order))
        {
            if (dismissed.Contains(destination.Id))
            {
                continue;
            }

            var platform = ChatPlatforms.FromDestination(destination.Kind);
            if (platform is not null && read.Contains(platform.Platform))
            {
                continue;
            }

            notes.Add(new ChatNote(destination.Id, NoteText(destination)));
        }

        return notes;
    }

    /// <summary>Why a destination's chat can't show here, and where she can read it instead.</summary>
    public static string NoteText(DestinationSettings destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return destination.Kind switch
        {
            DestinationKind.TikTok => TikTokNote,
            DestinationKind.YouTube => "YouTube chat doesn't show here yet. You can read it on YouTube.",
            DestinationKind.Kick => "Kick chat doesn't show here yet. You can read it on Kick.",
            DestinationKind.Twitch => "Twitch chat shows here once your Twitch channel name is on the Chat overlay page.",
            _ when string.IsNullOrWhiteSpace(destination.DisplayName) => "Chat from your other site doesn't show here. You can read it on that site.",
            _ => $"Chat from {destination.DisplayName.Trim()} doesn't show here. You can read it on that site.",
        };
    }

    /// <summary>A platform's chat connection, in plain words.</summary>
    public static ChatSourceView Source(ChatSourceStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var name = ChatPlatforms.Get(status.Platform).Name;
        return status.State switch
        {
            ChatConnectionState.Connected => new(status.Platform, name, "Connected", StudioTone.Ok, null),
            ChatConnectionState.Connecting => new(status.Platform, name, "Connecting", StudioTone.Busy, null),
            ChatConnectionState.Reconnecting => new(status.Platform, name, "Reconnecting", StudioTone.Busy, status.Problem),
            ChatConnectionState.Failed => new(status.Platform, name, "Needs attention", StudioTone.Error, status.Problem ?? $"Couldn't read {name} chat."),
            ChatConnectionState.NotSetUp => new(status.Platform, name, "Not set up", StudioTone.Neutral, null),
            _ => new(status.Platform, name, "Off", StudioTone.Neutral, null),
        };
    }

    /// <summary>The status of one platform, or "off" when Stream Studio doesn't read it.</summary>
    public static ChatSourceStatus Find(IReadOnlyList<ChatSourceStatus> sources, ChatPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return sources.FirstOrDefault(s => s.Platform == platform) ?? new ChatSourceStatus(platform, ChatConnectionState.Off, null, null);
    }

    /// <summary>What the panel says while there are no messages to show.</summary>
    public static ChatPanelEmpty Empty(IReadOnlyList<ChatSourceStatus> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0 || sources.All(s => s.State == ChatConnectionState.NotSetUp))
        {
            return new("Chat isn't set up yet", "Add your Twitch channel name or connect Kick or YouTube to see chat here.", true);
        }

        if (sources.Any(s => s.State == ChatConnectionState.Connected))
        {
            return new("No messages yet", "New messages show here as people chat.", false);
        }

        if (sources.Any(s => s.State == ChatConnectionState.Failed))
        {
            if (sources.Any(s => s.Platform == ChatPlatform.YouTube && s.State == ChatConnectionState.Failed)
                && !sources.Any(s => s.Platform is ChatPlatform.Twitch or ChatPlatform.Kick && s.State == ChatConnectionState.Failed))
            {
                return new("Chat can't be read right now", "Check your broadcast on the YouTube page.", false);
            }
            if (sources.Any(s => s.Platform == ChatPlatform.Kick && s.State == ChatConnectionState.Failed)
                && !sources.Any(s => s.Platform == ChatPlatform.Twitch && s.State == ChatConnectionState.Failed))
            {
                return new("Chat can't be read right now", "Check your connection on the Kick page.", false);
            }
            return new("Chat can't be read right now", "Check your Twitch channel name on the Chat overlay page.", true);
        }

        return new("Getting chat ready", "Messages show here in a moment.", false);
    }

    /// <summary>A Twitch badge as shown next to a name, or null for badges that aren't shown.</summary>
    public static ChatBadgeView? Badge(string? badge) => (badge ?? string.Empty).ToLowerInvariant() switch
    {
        "broadcaster" => StreamerBadge,
        "moderator" => ModeratorBadge,
        "vip" => VipBadge,
        "subscriber" or "founder" => SubscriberBadge,
        _ => null,
    };

    /// <summary>The panel's title while it's folded away: "Chat", or "Chat · 3 new" when messages came in meanwhile.</summary>
    public static string CollapsedTitle(int unseen) => unseen switch
    {
        <= 0 => "Chat",
        > 99 => "Chat · 99+ new",
        _ => $"Chat · {unseen} new",
    };

    /// <summary>The newest-messages button: "1 new message" or "5 new messages".</summary>
    public static string NewMessages(int count) => count switch
    {
        <= 1 => "1 new message",
        > 99 => "99+ new messages",
        _ => $"{count} new messages",
    };

    /// <summary>A name colour that's safe to put in a style: "#RRGGBB" from Twitch, or the fallback.</summary>
    public static string NameColor(string? color, string fallback = "#A78BFA") =>
        color is { Length: 7 } && color[0] == '#' && IsHex(color.AsSpan(1)) ? color : fallback;

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }

        return true;
    }

    private static int Order(DestinationSettings destination)
    {
        var index = Array.IndexOf(GoLivePresenter.DestinationOrder, destination.Id);
        return index < 0 ? int.MaxValue : index;
    }
}
