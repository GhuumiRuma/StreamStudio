using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamStudio.KickWebhook;

internal enum KickEventDecision { Deliver, Ignore, Unauthorized, Invalid, WrongChannel, NotConfigured }

internal static class KickEvent
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(2);
    private static readonly Regex TimestampFormat = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,9})?(?:Z|[+-]\d{2}:\d{2})$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static KickEventDecision Check(
        string id, string timestamp, string signature, string? eventType, string? version,
        byte[] body, string? configuredBroadcaster, RSA publicKey, DateTimeOffset now)
    {
        if (!KickSignature.Verify(id, timestamp, body, signature, publicKey)) return KickEventDecision.Unauthorized;
        if (!TimestampFormat.IsMatch(timestamp)
            || !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var sentAt))
            return KickEventDecision.Invalid;
        if (sentAt > now + MaxClockSkew) return KickEventDecision.Invalid;
        if (sentAt < now - MaxAge) return KickEventDecision.Ignore;
        if (eventType != "chat.message.sent" || version != "1") return KickEventDecision.Ignore;
        if (!long.TryParse(configuredBroadcaster, out var expected) || expected <= 0) return KickEventDecision.NotConfigured;

        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("broadcaster", out var broadcaster)
                || broadcaster.ValueKind != JsonValueKind.Object
                || !broadcaster.TryGetProperty("user_id", out var userId)
                || userId.ValueKind != JsonValueKind.Number
                || !userId.TryGetInt64(out var actual))
                return KickEventDecision.Invalid;
            if (actual != expected) return KickEventDecision.WrongChannel;
            if (!json.RootElement.TryGetProperty("message_id", out var messageId)
                || messageId.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(messageId.GetString())
                || !json.RootElement.TryGetProperty("sender", out var sender)
                || sender.ValueKind != JsonValueKind.Object
                || !sender.TryGetProperty("username", out var username)
                || username.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(username.GetString())
                || !json.RootElement.TryGetProperty("content", out var content)
                || content.ValueKind != JsonValueKind.String)
                return KickEventDecision.Invalid;
            return KickEventDecision.Deliver;
        }
        catch (JsonException)
        {
            return KickEventDecision.Invalid;
        }
    }
}
