using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Presentation.Chat;

/// <summary>
/// What the chat list in the app shows. It follows new messages while she's at the newest one. When she scrolls up to
/// read, it holds still, the way Twitch's own chat pauses: nothing is added and old messages aren't dropped, but a
/// message a moderator removes still disappears (<see cref="Without"/>), and a button counts the new messages waiting
/// below.
/// </summary>
public static class ChatListView
{
    /// <summary>The messages to show while following: each message once, oldest first.</summary>
    public static IReadOnlyList<ChatMessage> Following(IReadOnlyList<ChatMessage> latest)
    {
        ArgumentNullException.ThrowIfNull(latest);
        var seen = new HashSet<(ChatPlatform, string)>();
        var shown = new List<ChatMessage>(latest.Count);
        foreach (var message in latest)
        {
            if (seen.Add(Key(message))) shown.Add(message);
        }

        return shown;
    }

    /// <summary>
    /// What she's reading while scrolled up, after a moderator removed messages (a deleted message, a timeout or ban,
    /// or a cleared chat). Only removals take messages away here: old messages the feed lets go of to save memory
    /// stay where she's reading.
    /// </summary>
    public static IReadOnlyList<ChatMessage> Without(IReadOnlyList<ChatMessage> shown, ChatDeletion deletion)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(deletion);
        return shown.Any(deletion.Removes) ? shown.Where(m => !deletion.Removes(m)).ToArray() : shown;
    }

    /// <summary>How many messages in <paramref name="latest"/> aren't showing yet (the "new messages" count).</summary>
    public static int Unseen(IReadOnlyList<ChatMessage> shown, IReadOnlyList<ChatMessage> latest)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(latest);
        var showing = shown.Select(Key).ToHashSet();
        return latest.Select(Key).Distinct().Count(key => !showing.Contains(key));
    }

    /// <summary>A message's identity: ids are only unique within one platform.</summary>
    public static (ChatPlatform Platform, string Id) Key(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return (message.Platform, message.Id);
    }
}
