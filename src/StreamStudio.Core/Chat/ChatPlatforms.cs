using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Chat;

/// <summary>A picture Stream Studio sends: the main (landscape) picture, or TikTok's own tall picture.</summary>
public enum StreamPicture
{
    /// <summary>The landscape picture Twitch gets (YouTube, Kick and custom sites get the same one).</summary>
    Main,

    /// <summary>TikTok's own tall picture.</summary>
    TikTok,
}

/// <summary>
/// How Stream Studio shows one platform's chat.
/// </summary>
/// <param name="Name">The platform's name, shown to her and used as the logo's accessible label.</param>
/// <param name="Slug">The platform's short id in messages sent to the overlay page ("twitch").</param>
/// <param name="Logo">The logo file in the overlay's assets, or null to show <paramref name="Name"/> as a small badge
/// (for platforms whose brand rules don't allow a small logo; see "Platform logos in chat" in THIRD-PARTY-NOTICES.md).</param>
/// <param name="PictureHosts">Image servers its chat uses (emotes), allowed by the overlay page.</param>
/// <param name="OwnPicture">The picture its own viewers watch, or null when it has none of its own. Chat only ever
/// shows on its own platform's picture: Twitch's simulcasting rules don't allow other platforms' chat on Twitch,
/// and TikTok's LIVE rules don't allow information from other sites on TikTok.</param>
/// <param name="Destination">The Go Live destination it belongs to.</param>
public sealed record ChatPlatformInfo(
    ChatPlatform Platform,
    string Name,
    string Slug,
    string? Logo,
    IReadOnlyList<string> PictureHosts,
    StreamPicture? OwnPicture,
    DestinationKind Destination);

public static class ChatPlatforms
{
    public static IReadOnlyList<ChatPlatformInfo> All { get; } =
    [
        new(ChatPlatform.Twitch, "Twitch", "twitch", "platform-twitch.svg", ["static-cdn.jtvnw.net"], StreamPicture.Main, DestinationKind.Twitch),
        new(ChatPlatform.TikTok, "TikTok", "tiktok", null, [], StreamPicture.TikTok, DestinationKind.TikTok),
        new(ChatPlatform.YouTube, "YouTube", "youtube", null, [], null, DestinationKind.YouTube),
        new(ChatPlatform.Kick, "Kick", "kick", null, [], null, DestinationKind.Kick),
    ];

    public static ChatPlatformInfo Get(ChatPlatform platform) =>
        All.FirstOrDefault(p => p.Platform == platform) ?? throw new ArgumentOutOfRangeException(nameof(platform), platform, null);

    /// <summary>The chat platform behind a Go Live destination, or null for custom sites.</summary>
    public static ChatPlatformInfo? FromDestination(DestinationKind kind) => All.FirstOrDefault(p => p.Destination == kind);

    /// <summary>Every image server chat pictures may come from (for the overlay page's content rules).</summary>
    public static IReadOnlyList<string> PictureHosts { get; } = All.SelectMany(p => p.PictureHosts).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Every platform logo file the overlay serves.</summary>
    public static IReadOnlyList<string> LogoFiles { get; } = All.Select(p => p.Logo).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
}

/// <summary>The on-stream rule: each picture shows only its own platform's chat. The combined chat is for her, in the app.</summary>
public static class ChatOnStream
{
    /// <summary>Why Twitch chat stays off her TikTok picture, in plain words.</summary>
    public const string TikTokReason = "TikTok's rules for going live don't allow chat from other sites, so Twitch chat stays off your TikTok picture.";

    /// <summary>True when chat from <paramref name="platform"/> may show on <paramref name="picture"/>.</summary>
    /// <param name="chat">Her chat settings: <see cref="ChatOverlaySettings.ShowOnTikTok"/> lets Stream Studio's
    /// chat box show Twitch chat on TikTok anyway, because she asked for it.</param>
    public static bool Shows(StreamPicture picture, ChatPlatform platform, ChatOverlaySettings? chat = null)
    {
        if (ChatPlatforms.Get(platform).OwnPicture == picture) return true;
        return picture == StreamPicture.TikTok && platform == ChatPlatform.Twitch && chat?.ShowOnTikTok == true;
    }
}
