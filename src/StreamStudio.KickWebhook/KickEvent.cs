using System.Security.Cryptography;
using System.Text.Json;

namespace StreamStudio.KickWebhook;

internal enum KickEventDecision { Deliver, Ignore, Unauthorized, Invalid, WrongChannel, NotConfigured }

internal static class KickEvent
{
    public static KickEventDecision Check(
        string id, string timestamp, string signature, string? eventType, string? version,
        byte[] body, string? configuredBroadcaster, RSA publicKey)
    {
        if (!KickSignature.Verify(id, timestamp, body, signature, publicKey)) return KickEventDecision.Unauthorized;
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
