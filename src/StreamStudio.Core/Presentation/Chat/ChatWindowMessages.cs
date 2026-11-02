using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Presentation.Chat;

/// <summary>
/// The messages in the chat window over a game: Twitch only, newest at the bottom. They stay on screen until newer ones
/// push them out (the feed keeps the newest 100); nothing fades. While she scrolls back (only possible unlocked), what
/// she's reading holds still and new messages wait below, the way the chat panel does it. Locking it goes back to the
/// newest (<see cref="Follow"/>). A message a moderator removes goes at once, even from what she's reading.
/// </summary>
/// <param name="Shown">The messages showing, oldest first.</param>
/// <param name="Latest">The feed's newest messages, oldest first. The same as <paramref name="Shown"/> while following.</param>
/// <param name="Following">New messages show as they arrive.</param>
public sealed record ChatWindowMessages(IReadOnlyList<ChatMessage> Shown, IReadOnlyList<ChatMessage> Latest, bool Following)
{
    public static ChatWindowMessages Empty { get; } = new([], [], true);

    /// <summary>New messages waiting below while she's scrolled back.</summary>
    public int Unseen => Following ? 0 : ChatListView.Unseen(Shown, Latest);

    /// <summary>The feed's latest messages: they show at once while following, and wait below while she reads back.</summary>
    public ChatWindowMessages With(IReadOnlyList<ChatMessage> recent)
    {
        ArgumentNullException.ThrowIfNull(recent);
        var latest = ChatListView.Following(TwitchOnly(recent));
        return Following ? this with { Shown = latest, Latest = latest } : this with { Latest = latest };
    }

    /// <summary>A moderator removed messages: they go at once, from what she's reading too. The same instance when nothing changed.</summary>
    public ChatWindowMessages Without(ChatDeletion deletion)
    {
        ArgumentNullException.ThrowIfNull(deletion);
        var shown = ChatListView.Without(Shown, deletion);
        var latest = ChatListView.Without(Latest, deletion);
        return ReferenceEquals(shown, Shown) && ReferenceEquals(latest, Latest) ? this : this with { Shown = shown, Latest = latest };
    }

    /// <summary>She scrolled back to read: what shows holds still.</summary>
    public ChatWindowMessages Hold() => Following ? this with { Following = false } : this;

    /// <summary>Back to the newest messages (she scrolled to the bottom, or locked the window). The same instance when it was following.</summary>
    public ChatWindowMessages Follow() => Following ? this : this with { Shown = Latest, Following = true };

    private static IReadOnlyList<ChatMessage> TwitchOnly(IReadOnlyList<ChatMessage> recent) =>
        recent.All(m => m.Platform == ChatPlatform.Twitch) ? recent : recent.Where(m => m.Platform == ChatPlatform.Twitch).ToArray();
}
