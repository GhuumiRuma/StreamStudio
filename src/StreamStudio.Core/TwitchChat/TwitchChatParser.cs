using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StreamStudio.Core.Chat;

namespace StreamStudio.Core.TwitchChat;

internal static partial class TwitchChatParser
{
    public static string? ParseChannel(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var text = input.Trim().Trim('/');
        if (Uri.TryCreate(text.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? text : "https://" + text, UriKind.Absolute, out var uri)
            && uri.Host.EndsWith("twitch.tv", StringComparison.OrdinalIgnoreCase))
        {
            text = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        }

        text = text.Trim().TrimStart('#', '@').ToLowerInvariant();
        return ChannelPattern().IsMatch(text) ? text : null;
    }

    public static IrcMessage ParseLine(string line)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        var rest = line;
        if (rest.StartsWith('@'))
        {
            var space = rest.IndexOf(' ', StringComparison.Ordinal);
            if (space < 0) return new IrcMessage(tags, null, rest, [], null);
            foreach (var tag in rest[1..space].Split(';'))
            {
                var parts = tag.Split('=', 2);
                tags[parts[0]] = parts.Length == 2 ? UnescapeTag(parts[1]) : string.Empty;
            }
            rest = rest[(space + 1)..];
        }

        string? prefix = null;
        if (rest.StartsWith(':'))
        {
            var space = rest.IndexOf(' ', StringComparison.Ordinal);
            if (space < 0) return new IrcMessage(tags, rest[1..], string.Empty, [], null);
            prefix = rest[1..space];
            rest = rest[(space + 1)..];
        }

        string? trailing = null;
        var trailingIndex = rest.IndexOf(" :", StringComparison.Ordinal);
        if (trailingIndex >= 0)
        {
            trailing = rest[(trailingIndex + 2)..];
            rest = rest[..trailingIndex];
        }
        else if (rest.StartsWith(':'))
        {
            trailing = rest[1..];
            rest = string.Empty;
        }

        var tokens = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var command = tokens.FirstOrDefault() ?? string.Empty;
        var parameters = tokens.Skip(1).ToArray();
        return new IrcMessage(tags, prefix, command, parameters, trailing);
    }

    public static ChatMessage? ToMessage(IrcMessage message, TimeProvider timeProvider)
    {
        if (!string.Equals(message.Command, "PRIVMSG", StringComparison.OrdinalIgnoreCase)) return null;
        var text = message.Trailing ?? string.Empty;
        var isAction = text.StartsWith("\u0001ACTION ", StringComparison.Ordinal) && text.EndsWith('\u0001');
        if (isAction) text = text[8..^1];
        var login = message.Prefix?.Split('!', 2)[0].ToLowerInvariant() ?? string.Empty;
        var display = message.Tags.TryGetValue("display-name", out var dn) && !string.IsNullOrWhiteSpace(dn) ? dn : login;
        var id = message.Tags.TryGetValue("id", out var idValue) && !string.IsNullOrWhiteSpace(idValue) ? idValue : Guid.NewGuid().ToString("N");
        var badges = message.Tags.TryGetValue("badges", out var badgesValue) ? ParseBadges(badgesValue) : [];
        var timestamp = message.Tags.TryGetValue("tmi-sent-ts", out var sent) && long.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : timeProvider.GetUtcNow();
        var fragments = BuildFragments(text, message.Tags.TryGetValue("emotes", out var emotes) ? emotes : string.Empty);
        return new ChatMessage(id, login, display, message.Tags.TryGetValue("color", out var color) && color.Length > 0 ? color : null, fragments, badges, isAction, timestamp, ChatPlatform.Twitch);
    }

    public static ChatDeletion? ToDeletion(IrcMessage message)
    {
        if (string.Equals(message.Command, "CLEARMSG", StringComparison.OrdinalIgnoreCase))
        {
            return message.Tags.TryGetValue("target-msg-id", out var id) ? new ChatDeletion(id, null, false, ChatPlatform.Twitch) : null;
        }

        if (string.Equals(message.Command, "CLEARCHAT", StringComparison.OrdinalIgnoreCase))
        {
            var user = message.Trailing;
            return string.IsNullOrWhiteSpace(user) ? new ChatDeletion(null, null, true, ChatPlatform.Twitch) : new ChatDeletion(null, user.ToLowerInvariant(), false, ChatPlatform.Twitch);
        }

        return null;
    }

    private static IReadOnlyList<ChatFragment> BuildFragments(string text, string emotes)
    {
        var ranges = new List<(int Start, int End, string Id)>();
        foreach (var group in emotes.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = group.Split(':', 2);
            if (parts.Length != 2) continue;
            foreach (var range in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var bounds = range.Split('-', 2);
                if (bounds.Length == 2 && int.TryParse(bounds[0], out var start) && int.TryParse(bounds[1], out var end) && end >= start)
                {
                    ranges.Add((start, end, parts[0]));
                }
            }
        }

        ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
        var codePoints = text.EnumerateRunes().Select(r => r.ToString()).ToArray();
        var result = new List<ChatFragment>();
        var index = 0;
        foreach (var range in ranges)
        {
            if (range.Start < index || range.Start >= codePoints.Length) continue;
            if (range.Start > index) result.Add(new ChatFragment(string.Concat(codePoints[index..range.Start])));
            var end = Math.Min(range.End, codePoints.Length - 1);
            result.Add(new ChatFragment(string.Concat(codePoints[range.Start..(end + 1)]), range.Id));
            index = end + 1;
        }

        if (index < codePoints.Length) result.Add(new ChatFragment(string.Concat(codePoints[index..])));
        if (result.Count == 0) result.Add(new ChatFragment(text));
        return result;
    }

    private static IReadOnlyList<string> ParseBadges(string badges) => badges.Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(b => b.Split('/', 2)[0])
        .Where(b => b.Length > 0)
        .ToArray();

    private static string UnescapeTag(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '\\') { builder.Append(c); continue; }
            if (++i >= value.Length) break;
            builder.Append(value[i] switch
            {
                's' => ' ',
                ':' => ';',
                '\\' => '\\',
                'r' => '\r',
                'n' => '\n',
                _ => value[i],
            });
        }
        return builder.ToString();
    }

    [GeneratedRegex("^[a-z0-9_]{3,25}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelPattern();
}

internal sealed record IrcMessage(IReadOnlyDictionary<string, string> Tags, string? Prefix, string Command, IReadOnlyList<string> Parameters, string? Trailing);

