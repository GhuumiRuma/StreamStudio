using System.Text;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Platforms;

/// <summary>Whether Stream Studio can read and change her channel on a platform (0.11.0).</summary>
public enum ChannelConnection
{
    /// <summary>Not set up yet (for Twitch: no Client ID yet).</summary>
    NotSetUp,

    /// <summary>Set up, but not signed in.</summary>
    NotConnected,

    /// <summary>Waiting for her to approve the sign-in in her browser.</summary>
    Connecting,

    Connected,

    /// <summary>The sign-in ran out or was taken back: she connects again.</summary>
    NeedsReconnect,
}

public enum ViewerCountKind
{
    /// <summary>Nothing to show: she isn't live there, or it isn't connected.</summary>
    None,

    /// <summary>She just went live and the platform doesn't list the stream yet.</summary>
    Starting,

    Count,

    /// <summary>She's been live a while, but the platform doesn't list the stream.</summary>
    NotListed,

    /// <summary>The platform couldn't be asked a few times in a row, and there's no number yet.</summary>
    Unavailable,
}

/// <summary>Her viewer count on a platform, or why there isn't one.</summary>
public sealed record ViewerCount(ViewerCountKind Kind, int Viewers = 0)
{
    public static ViewerCount None { get; } = new(ViewerCountKind.None);

    public static ViewerCount Starting { get; } = new(ViewerCountKind.Starting);

    public static ViewerCount NotListed { get; } = new(ViewerCountKind.NotListed);

    public static ViewerCount Unavailable { get; } = new(ViewerCountKind.Unavailable);

    public static ViewerCount Of(int viewers) => new(ViewerCountKind.Count, Math.Max(0, viewers));
}

/// <summary>What the pages show about a platform: connected or not, who as, and her viewer count.</summary>
/// <param name="AccountName">Her name on the platform once she's connected, or null.</param>
/// <param name="Target">What a title change goes to when that can change while connected (YouTube's chosen broadcast), or null.</param>
public sealed record ChannelStatus(ChannelConnection Connection, string? AccountName, ViewerCount Viewers, string? Target = null)
{
    public static ChannelStatus NotSetUp { get; } = new(ChannelConnection.NotSetUp, null, ViewerCount.None);

    public bool Connected => Connection == ChannelConnection.Connected;
}

public enum TitleProblem
{
    None,
    NotConnected,
    SignInExpired,
    Empty,
    TooLong,

    /// <summary>The platform said no (the detail says what it said).</summary>
    Refused,

    /// <summary>The platform asked to wait before asking again.</summary>
    Busy,

    NoInternet,

    /// <summary>No broadcast has been selected for this platform.</summary>
    NoBroadcast,
}

/// <summary>The title the platform has, or why it couldn't be read or changed.</summary>
/// <param name="Detail">What the platform said, masked and short, for <see cref="TitleProblem.Refused"/>.</param>
public sealed record TitleResult(string? Title, TitleProblem Problem = TitleProblem.None, string? Detail = null)
{
    public bool Ok => Problem == TitleProblem.None;

    public static TitleResult Failed(TitleProblem problem, string? detail = null) => new(null, problem, detail);
}

/// <summary>
/// One platform's channel, for the pages: her viewer count while she's live, and her stream title.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when <see cref="Status"/> changes, and only then.
/// </summary>
public interface IChannelPlatform : INotifyChanged
{
    /// <summary>The destination it belongs to ("twitch").</summary>
    string DestinationId { get; }

    /// <summary>The platform's name, for the words on the pages ("Twitch").</summary>
    string Name { get; }

    /// <summary>The page where she connects it.</summary>
    string ConnectRoute { get; }

    /// <summary>The longest title the platform takes.</summary>
    int TitleMaxLength { get; }

    ChannelStatus Status { get; }

    /// <summary>Her current title on the platform. Works when she isn't live too.</summary>
    Task<TitleResult> ReadTitleAsync(CancellationToken cancellationToken = default);

    /// <summary>Changes only her title, then reads it back. Works when she isn't live too; viewers see it right away.</summary>
    Task<TitleResult> UpdateTitleAsync(string title, CancellationToken cancellationToken = default);
}

/// <summary>A stream title as plain text.</summary>
public static class TitleText
{
    /// <summary>Twitch's longest title.</summary>
    public const int TwitchMaxLength = 140;

    /// <summary>
    /// Plain text on one line: line breaks and tabs become one space, other control characters are dropped, and spaces at
    /// the ends are trimmed. Emoji and other letters stay as they are.
    /// </summary>
    public static string Clean(string? title)
    {
        if (string.IsNullOrEmpty(title)) return string.Empty;
        var builder = new StringBuilder(title.Length);
        var lastWasBreak = false;
        foreach (var c in title)
        {
            if (c is '\r' or '\n' or '\t' or '\u2028' or '\u2029' or '\u0085')
            {
                if (!lastWasBreak) builder.Append(' ');
                lastWasBreak = true;
                continue;
            }

            lastWasBreak = false;
            if (char.IsControl(c)) continue;
            builder.Append(c);
        }

        return builder.ToString().Trim();
    }

    /// <summary>The length the platform counts (UTF-16 units, the same as the title box), after <see cref="Clean"/>.</summary>
    public static int Length(string? title) => Clean(title).Length;
}
