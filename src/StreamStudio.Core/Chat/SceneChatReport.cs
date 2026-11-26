using StreamStudio.Core.Common;

namespace StreamStudio.Core.Chat;

/// <summary>A chat box from another site in her scenes: today, a Streamlabs chat box page.</summary>
/// <param name="SceneName">The scene it's in (for one inside a group, the scene the group is in).</param>
/// <param name="SourceName">Its name in the scene.</param>
/// <param name="Visible">It shows in that scene.</param>
/// <param name="ShownOnTikTok">She chose to show it on TikTok's picture anyway.</param>
public sealed record ChatBoxInScene(string SceneName, string SourceName, bool Visible, bool ShownOnTikTok);

/// <summary>What the video engine found about chat in her scenes, for the notes before she goes live.</summary>
public sealed record SceneChatReport(IReadOnlyList<ChatBoxInScene> ChatBoxes)
{
    public static SceneChatReport Empty { get; } = new([]);

    /// <summary>True when a chat box shows in at least one of her scenes.</summary>
    public bool AnyVisible => ChatBoxes.Any(box => box.Visible);

    /// <summary>Chat boxes she chose to show on TikTok's picture anyway.</summary>
    public IReadOnlyList<ChatBoxInScene> ShownOnTikTok => ChatBoxes.Where(box => box.Visible && box.ShownOnTikTok).ToArray();
}

/// <summary>
/// Keeps Twitch chat off TikTok's own picture with the built-in engine (Stream Studio's chat box, and chat box pages
/// in her scenes), and reads where chat is in her scenes.
/// </summary>
public interface ITikTokChatGuard : INotifyChanged
{
    /// <summary>Chat boxes in her scenes as last read, or null before the first read or without the built-in engine.</summary>
    SceneChatReport? Report { get; }

    /// <summary>Reads her scenes again, in the background. Calls made meanwhile share one read.</summary>
    void Refresh();
}
