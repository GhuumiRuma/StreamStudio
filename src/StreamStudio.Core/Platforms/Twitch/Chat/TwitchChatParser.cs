using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Platforms.Twitch.Chat;

internal static partial class TwitchChatParser
{
    // Names Twitch sends with nearly every message, shared so each message doesn't allocate them again.
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_tagNames = new HashSet<string>(
    [
        "badge-info", "badges", "ban-duration", "bits", "client-nonce", "color", "display-name", "emote-only", "emote-sets", "emotes",
        "first-msg", "flags", "followers-only", "id", "login", "mod", "msg-id", "r9k", "reply-parent-display-name", "reply-parent-msg-body",
        "reply-parent-msg-id", "reply-parent-user-id", "reply-parent-user-login", "reply-thread-parent-display-name",
        "reply-thread-parent-msg-id", "reply-thread-parent-user-id", "reply-thread-parent-user-login", "returning-chatter", "room-id",
        "slow", "source-badge-info", "source-badges", "source-id", "source-only", "source-room-id", "subs-only", "subscriber", "system-msg",
        "target-msg-id", "target-user-id", "tmi-sent-ts", "turbo", "user-id", "user-type", "vip",
    ], StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_commands = new HashSet<string>(
    [
        "PRIVMSG", "PING", "PONG", "CLEARMSG", "CLEARCHAT", "USERNOTICE", "USERSTATE", "ROOMSTATE", "GLOBALUSERSTATE", "NOTICE",
        "JOIN", "PART", "CAP", "RECONNECT", "001", "002", "003", "004", "353", "366", "372", "375", "376",
    ], StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_badgeNames = new HashSet<string>(
    [
        "broadcaster", "moderator", "vip", "subscriber", "founder", "premium", "turbo", "partner", "staff", "admin", "global_mod",
        "artist-badge", "bits", "bits-leader", "sub-gifter", "sub-gift-leader", "no_audio", "no_video", "glhf-pledge", "predictions",
    ], StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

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
        var rest = line.AsSpan();
        if (rest.StartsWith('@'))
        {
            var space = rest.IndexOf(' ');
            if (space < 0) return new IrcMessage(tags, null, line, [], null);
            ReadTags(rest[1..space], tags);
            rest = rest[(space + 1)..];
        }

        string? prefix = null;
        if (rest.StartsWith(':'))
        {
            var space = rest.IndexOf(' ');
            if (space < 0) return new IrcMessage(tags, rest[1..].ToString(), string.Empty, [], null);
            prefix = rest[1..space].ToString();
            rest = rest[(space + 1)..];
        }

        string? trailing = null;
        var trailingIndex = rest.IndexOf(" :", StringComparison.Ordinal);
        if (trailingIndex >= 0)
        {
            trailing = rest[(trailingIndex + 2)..].ToString();
            rest = rest[..trailingIndex];
        }
        else if (rest.StartsWith(':'))
        {
            trailing = rest[1..].ToString();
            rest = default;
        }

        var command = string.Empty;
        var parameters = new string[Math.Max(0, CountWords(rest) - 1)];
        var word = -1;
        foreach (var range in rest.Split(' '))
        {
            var text = rest[range];
            if (text.IsEmpty) continue;
            if (++word == 0) command = Known(s_commands, text);
            else parameters[word - 1] = text.ToString();
        }

        return new IrcMessage(tags, prefix, command, parameters, trailing);
    }

    /// <summary>Reads <c>key=value;key=value</c>; a later key replaces an earlier one, as before.</summary>
    private static void ReadTags(ReadOnlySpan<char> section, Dictionary<string, string> tags)
    {
        tags.EnsureCapacity(section.Count(';') + 1);
        foreach (var range in section.Split(';'))
        {
            var tag = section[range];
            var equals = tag.IndexOf('=');
            var key = Known(s_tagNames, equals < 0 ? tag : tag[..equals]);
            tags[key] = equals < 0 ? string.Empty : UnescapeTag(tag[(equals + 1)..]);
        }
    }

    private static int CountWords(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var range in text.Split(' '))
        {
            if (!text[range].IsEmpty) count++;
        }

        return count;
    }

    /// <summary>The shared copy of a name Twitch sends with every message, so it isn't allocated again each time.</summary>
    private static string Known(HashSet<string>.AlternateLookup<ReadOnlySpan<char>> known, ReadOnlySpan<char> text) =>
        known.TryGetValue(text, out var shared) ? shared : text.ToString();

    public static ChatMessage? ToMessage(IrcMessage message, TimeProvider timeProvider)
    {
        if (!string.Equals(message.Command, "PRIVMSG", StringComparison.OrdinalIgnoreCase)) return null;
        var text = message.Trailing ?? string.Empty;
        var isAction = text.StartsWith("\u0001ACTION ", StringComparison.Ordinal) && text.EndsWith('\u0001');
        if (isAction) text = text[8..^1];
        var login = message.Prefix is { } prefix ? LoginOf(prefix) : string.Empty;
        var display = message.Tags.TryGetValue("display-name", out var dn) && !string.IsNullOrWhiteSpace(dn) ? dn : login;
        var id = message.Tags.TryGetValue("id", out var idValue) && !string.IsNullOrWhiteSpace(idValue) ? idValue : Guid.NewGuid().ToString("N");
        var badges = message.Tags.TryGetValue("badges", out var badgesValue) ? ParseBadges(badgesValue) : [];
        var timestamp = message.Tags.TryGetValue("tmi-sent-ts", out var sent) && long.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : timeProvider.GetUtcNow();
        var fragments = BuildFragments(text, message.Tags.TryGetValue("emotes", out var emotes) ? emotes : string.Empty);
        return new ChatMessage(id, login, display, message.Tags.TryGetValue("color", out var color) && color.Length > 0 ? color : null, fragments, badges, isAction, timestamp, ChatPlatform.Twitch);
    }

    /// <summary>The login in <c>login!user@host</c>, lowercased.</summary>
    private static string LoginOf(string prefix)
    {
        var bang = prefix.IndexOf('!');
        return (bang < 0 ? prefix : prefix[..bang]).ToLowerInvariant();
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
        var ranges = EmoteRanges(emotes);

        // Twitch counts emote positions in code points. Without surrogates each code point is one char; otherwise
        // offsets[i] is where code point i starts.
        int[]? offsets = null;
        var count = text.Length;
        if (text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
        {
            offsets = CodePointOffsets(text);
            if (offsets is null) return BuildFragmentsFromRunes(text, ranges);
            count = offsets.Length - 1;
        }

        var result = new List<ChatFragment>(ranges is null ? 1 : (ranges.Count * 2) + 1);
        var index = 0;
        if (ranges is not null)
        {
            foreach (var range in ranges)
            {
                if (range.Start < index || range.Start >= count) continue;
                if (range.Start > index) result.Add(new ChatFragment(Slice(text, offsets, index, range.Start)));
                var end = Math.Min(range.End, count - 1);
                result.Add(new ChatFragment(Slice(text, offsets, range.Start, end + 1), range.Id));
                index = end + 1;
            }
        }

        if (index < count) result.Add(new ChatFragment(Slice(text, offsets, index, count)));
        if (result.Count == 0) result.Add(new ChatFragment(text));
        return result;
    }

    /// <summary>The text of code points <paramref name="from"/> up to (not including) <paramref name="to"/>.</summary>
    private static string Slice(string text, int[]? offsets, int from, int to)
    {
        var start = offsets is null ? from : offsets[from];
        var end = offsets is null ? to : offsets[to];
        return start == 0 && end == text.Length ? text : text[start..end];
    }

    /// <summary>Where each code point starts, plus the text's length at the end; null if there's a lone surrogate.</summary>
    private static int[]? CodePointOffsets(string text)
    {
        var offsets = new List<int>(text.Length + 1);
        for (var i = 0; i < text.Length;)
        {
            offsets.Add(i);
            if (Rune.DecodeFromUtf16(text.AsSpan(i), out _, out var used) != OperationStatus.Done) return null;
            i += used;
        }

        offsets.Add(text.Length);
        return [.. offsets];
    }

    /// <summary>Text with a lone surrogate: each one reads as U+FFFD, as it always has.</summary>
    private static List<ChatFragment> BuildFragmentsFromRunes(string text, List<(int Start, int End, string Id)>? ranges)
    {
        var codePoints = text.EnumerateRunes().Select(r => r.ToString()).ToArray();
        var result = new List<ChatFragment>();
        var index = 0;
        foreach (var range in ranges ?? [])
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

    /// <summary>Reads <c>id:start-end,start-end/id:start-end</c>, sorted by start; null when there are none.</summary>
    private static List<(int Start, int End, string Id)>? EmoteRanges(string emotes)
    {
        List<(int Start, int End, string Id)>? ranges = null;
        var all = emotes.AsSpan();
        foreach (var groupRange in all.Split('/'))
        {
            var group = all[groupRange];
            var colon = group.IndexOf(':');
            if (colon < 0) continue;
            string? id = null;
            var positions = group[(colon + 1)..];
            foreach (var positionRange in positions.Split(','))
            {
                var position = positions[positionRange];
                var dash = position.IndexOf('-');
                if (dash >= 0 && int.TryParse(position[..dash], out var start) && int.TryParse(position[(dash + 1)..], out var end) && end >= start)
                {
                    (ranges ??= []).Add((start, end, id ??= group[..colon].ToString()));
                }
            }
        }

        ranges?.Sort((a, b) => a.Start.CompareTo(b.Start));
        return ranges;
    }

    private static IReadOnlyList<string> ParseBadges(string badges)
    {
        var all = badges.AsSpan();
        var count = 0;
        foreach (var range in all.Split(','))
        {
            if (!BadgeName(all[range]).IsEmpty) count++;
        }

        if (count == 0) return [];
        var names = new string[count];
        count = 0;
        foreach (var range in all.Split(','))
        {
            var name = BadgeName(all[range]);
            if (!name.IsEmpty) names[count++] = Known(s_badgeNames, name);
        }

        return names;
    }

    /// <summary>The badge's name in <c>name/version</c>.</summary>
    private static ReadOnlySpan<char> BadgeName(ReadOnlySpan<char> badge)
    {
        var slash = badge.IndexOf('/');
        return slash < 0 ? badge : badge[..slash];
    }

    private static string UnescapeTag(ReadOnlySpan<char> value)
    {
        var first = value.IndexOf('\\');
        if (first < 0) return value.Length switch
        {
            0 => string.Empty,
            1 when value[0] == '0' => "0",
            1 when value[0] == '1' => "1",
            _ => value.ToString(),
        };

        var builder = new StringBuilder(value.Length);
        builder.Append(value[..first]);
        for (var i = first; i < value.Length; i++)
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

