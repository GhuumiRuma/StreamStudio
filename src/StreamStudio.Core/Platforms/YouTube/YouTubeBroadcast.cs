using System.Text.Json;
using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Platforms.YouTube;

public sealed record YouTubeBroadcast(string Id, string Title, bool IsLive, string? ChatId);

internal sealed record YouTubeVideo(string Title, int? Viewers, JsonElement Snippet);

internal sealed record YouTubeChatPage(string NextPage, TimeSpan Delay, IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<ChatDeletion> Deletions, bool Offline);
