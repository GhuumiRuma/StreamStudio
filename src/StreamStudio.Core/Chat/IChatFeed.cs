namespace StreamStudio.Core.Chat;

/// <summary>How one platform's chat is doing, in plain words.</summary>
/// <param name="Channel">The channel being read, or null.</param>
/// <param name="Problem">What's wrong, in plain words (e.g. "That channel doesn't exist or is suspended."), or null.</param>
public sealed record ChatSourceStatus(ChatPlatform Platform, ChatConnectionState State, string? Channel, string? Problem);

/// <summary>
/// All the chat Stream Studio reads, merged into one read-only feed with the platform on every message. The chat panel,
/// the Chat page and the overlay all use this one feed, so each platform has one connection. Messages are filtered
/// (commands, bots, blocked people) before they're raised.
/// </summary>
public interface IChatFeed
{
    /// <summary>Recent messages from every platform, oldest first (up to 100 per platform), after filtering and removals.</summary>
    IReadOnlyList<ChatMessage> Recent { get; }

    /// <summary>One entry per platform Stream Studio reads.</summary>
    IReadOnlyList<ChatSourceStatus> Sources { get; }

    event EventHandler<ChatMessage>? MessageReceived;

    event EventHandler<ChatDeletion>? MessageDeleted;

    /// <summary>A platform's connection changed (see <see cref="Sources"/>).</summary>
    event EventHandler? StateChanged;

    /// <summary>
    /// Reads chat while the returned lease is open (the chat panel or the Chat page is showing). Chat is also read while
    /// the on-stream chat box is on. When nothing shows chat, the connections close a minute later.
    /// </summary>
    IDisposable Watch();
}

/// <summary>One platform's read-only chat. Adding a platform means adding one of these.</summary>
public interface IChatSource
{
    ChatPlatform Platform { get; }

    ChatSourceStatus Status { get; }

    /// <summary>Connects while wanted. When no longer wanted it disconnects and raises a removal of all its messages.</summary>
    void SetWanted(bool wanted);

    event EventHandler<ChatMessage>? MessageReceived;

    event EventHandler<ChatDeletion>? MessageDeleted;

    event EventHandler? StatusChanged;
}
