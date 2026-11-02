using System.Text.Json.Serialization;

namespace StreamStudio.Core.Chat;

/// <summary>
/// Where a chat message comes from. Stream Studio reads Twitch chat only for now; the others are here so a platform
/// can be added later as one more <see cref="IChatSource"/>, without changing the chat panel or the overlay.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChatPlatform>))]
public enum ChatPlatform
{
    [JsonStringEnumMemberName("twitch")] Twitch,
    [JsonStringEnumMemberName("tiktok")] TikTok,
    [JsonStringEnumMemberName("youtube")] YouTube,
    [JsonStringEnumMemberName("kick")] Kick,
}

/// <summary>How a chat source's connection is doing. <see cref="NotSetUp"/> = nothing to read yet (e.g. no channel name).</summary>
public enum ChatConnectionState { Off, Connecting, Connected, Reconnecting, Failed, NotSetUp }

/// <summary>A piece of a chat message: plain text, or an emote (render as an image).</summary>
public sealed record ChatFragment(string Text, string? EmoteId = null)
{
    private readonly string? _emoteUrl;

    public bool IsEmote => EmoteId is not null;

    /// <summary>The emote's picture. Twitch emotes come from Twitch's emote server (dark theme, 2x) unless a source sets its own.</summary>
    public string? EmoteUrl
    {
        get => _emoteUrl ?? (EmoteId is null ? null : $"https://static-cdn.jtvnw.net/emoticons/v2/{EmoteId}/default/dark/2.0");
        init => _emoteUrl = value;
    }
}

/// <summary>A chat message from one platform, already split into text and emote fragments.</summary>
public sealed record ChatMessage(
    string Id,
    string UserLogin,
    string DisplayName,
    string? Color,
    IReadOnlyList<ChatFragment> Fragments,
    IReadOnlyList<string> Badges,
    bool IsAction,
    DateTimeOffset Timestamp,
    ChatPlatform Platform)
{
    public string PlainText => string.Concat(Fragments.Select(f => f.Text));

    /// <summary>The platform's name, e.g. "Twitch": the logo's accessible label, or the badge text when there's no logo.</summary>
    public string PlatformName => ChatPlatforms.Get(Platform).Name;

    /// <summary>The platform's logo file (e.g. "platform-twitch.svg"), or null to show <see cref="PlatformName"/> as a small badge.</summary>
    public string? PlatformLogo => ChatPlatforms.Get(Platform).Logo;
}

/// <summary>
/// Moderation removals on one platform: one message (MessageId), all of a user's messages (UserLogin), or the whole
/// chat (All). Message ids and user names are only unique within a platform, so removals never cross platforms.
/// </summary>
public sealed record ChatDeletion(string? MessageId, string? UserLogin, bool All, ChatPlatform Platform)
{
    /// <summary>True when <paramref name="message"/> is one of the messages this removes.</summary>
    public bool Removes(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Platform != Platform) return false;
        if (All) return true;
        if (MessageId is not null) return string.Equals(message.Id, MessageId, StringComparison.Ordinal);
        return UserLogin is not null && string.Equals(message.UserLogin, UserLogin, StringComparison.OrdinalIgnoreCase);
    }
}
