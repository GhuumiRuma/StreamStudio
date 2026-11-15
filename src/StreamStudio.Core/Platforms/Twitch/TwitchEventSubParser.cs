using System.Text.Json;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Platforms.Twitch;

internal enum EventSubFrameKind
{
    Welcome,
    Keepalive,
    Notification,
    Reconnect,
    Revocation,

    /// <summary>A message type Twitch's docs didn't list when this was written: ignored.</summary>
    Other,
}

/// <summary>One message from Twitch's EventSub WebSocket, with only the parts Stream Studio uses.</summary>
/// <param name="MessageId">Twitch's id for the message, for spotting one sent twice.</param>
internal sealed record EventSubFrame(EventSubFrameKind Kind, string MessageId)
{
    /// <summary>Welcome: the session's id, which subscriptions name.</summary>
    public string? SessionId { get; init; }

    /// <summary>Welcome: how long Twitch may stay quiet before the connection counts as lost.</summary>
    public int? KeepaliveSeconds { get; init; }

    /// <summary>Reconnect: where to connect next.</summary>
    public string? ReconnectUrl { get; init; }

    /// <summary>Notification or revocation: the event type ("channel.follow").</summary>
    public string? SubscriptionType { get; init; }

    /// <summary>Revocation: why Twitch stopped sending it ("authorization_revoked", "user_removed", "version_removed").</summary>
    public string? RevokedBecause { get; init; }

    /// <summary>Notification: the event itself.</summary>
    public JsonElement Event { get; init; }

    public override string ToString() => $"EventSub {Kind}";
}

/// <summary>Reads Twitch's EventSub messages, exactly as Twitch's docs describe them. Never logs what's in them.</summary>
internal static class TwitchEventSubParser
{
    /// <summary>The message, or null when it isn't JSON in the shape Twitch's docs describe.</summary>
    public static EventSubFrame? Parse(ReadOnlyMemory<byte> utf8)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object
                || Text(metadata, "message_id") is not { Length: > 0 } id
                || Text(metadata, "message_type") is not { Length: > 0 } type)
            {
                return null;
            }

            var payload = root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
            var session = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("session", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
            switch (type)
            {
                case "session_welcome":
                    if (session.ValueKind != JsonValueKind.Object || Text(session, "id") is not { Length: > 0 } sessionId) return null;
                    return new EventSubFrame(EventSubFrameKind.Welcome, id)
                    {
                        SessionId = sessionId,
                        KeepaliveSeconds = Number(session, "keepalive_timeout_seconds") is { } seconds && seconds is > 0 and <= 3600 ? (int)seconds : null,
                    };
                case "session_keepalive":
                    return new EventSubFrame(EventSubFrameKind.Keepalive, id);
                case "session_reconnect":
                    return new EventSubFrame(EventSubFrameKind.Reconnect, id) { ReconnectUrl = session.ValueKind == JsonValueKind.Object ? Text(session, "reconnect_url") : null };
                case "notification":
                    if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("event", out var evt) || evt.ValueKind != JsonValueKind.Object) return null;
                    return new EventSubFrame(EventSubFrameKind.Notification, id)
                    {
                        SubscriptionType = Text(metadata, "subscription_type") ?? SubscriptionText(payload, "type"),
                        Event = evt.Clone(),
                    };
                case "revocation":
                    return new EventSubFrame(EventSubFrameKind.Revocation, id)
                    {
                        SubscriptionType = Text(metadata, "subscription_type") ?? SubscriptionText(payload, "type"),
                        RevokedBecause = SubscriptionText(payload, "status"),
                    };
                default:
                    return new EventSubFrame(EventSubFrameKind.Other, id);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that isn't readable text (a lone surrogate escape, say).
            return null;
        }
    }

    /// <summary>
    /// The alert for an event, or null when it isn't one: an event type Stream Studio doesn't read, a field Twitch's docs
    /// say is always there missing, or a gifted sub's own "new sub" event (the gift's event already counts it, so 50 gifts
    /// make one alert, not 51).
    /// </summary>
    public static AlertEvent? ToAlert(string? subscriptionType, JsonElement evt)
    {
        if (evt.ValueKind != JsonValueKind.Object || AlertCatalog.ForEvent(subscriptionType) is not { } info) return null;
        switch (info.Kind)
        {
            case AlertKind.Follow:
                return Named(evt) is { } follower ? new AlertEvent(AlertKind.Follow, follower) : null;
            case AlertKind.Subscribe:
                if (Flag(evt, "is_gift")) return null;
                return Named(evt) is { } subscriber ? new AlertEvent(AlertKind.Subscribe, subscriber) { Tier = AlertText.Tier(Text(evt, "tier")) } : null;
            case AlertKind.Resubscribe:
                return Named(evt) is { } resubscriber
                    ? new AlertEvent(AlertKind.Resubscribe, resubscriber)
                    {
                        Amount = Number(evt, "cumulative_months") ?? 0,
                        Tier = AlertText.Tier(Text(evt, "tier")),
                        Message = evt.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object ? Text(message, "text") : null,
                    }
                    : null;
            case AlertKind.GiftSubs:
                return Number(evt, "total") is { } total and > 0
                    ? new AlertEvent(AlertKind.GiftSubs, Flag(evt, "is_anonymous") ? "Anonymous" : Named(evt) ?? "Anonymous")
                    {
                        Amount = total,
                        Tier = AlertText.Tier(Text(evt, "tier")),
                    }
                    : null;
            case AlertKind.Cheer:
                return Number(evt, "bits") is { } bits and > 0
                    ? new AlertEvent(AlertKind.Cheer, Flag(evt, "is_anonymous") ? "Anonymous" : Named(evt) ?? "Anonymous") { Amount = bits, Message = Text(evt, "message") }
                    : null;
            case AlertKind.Raid:
                return (Text(evt, "from_broadcaster_user_name") ?? Text(evt, "from_broadcaster_user_login")) is { Length: > 0 } raider
                    ? new AlertEvent(AlertKind.Raid, raider) { Amount = Math.Max(0, Number(evt, "viewers") ?? 0) }
                    : null;
            case AlertKind.Redemption:
                return Named(evt) is { } redeemer
                    ? new AlertEvent(AlertKind.Redemption, redeemer)
                    {
                        Reward = evt.TryGetProperty("reward", out var reward) && reward.ValueKind == JsonValueKind.Object ? Text(reward, "title") : null,
                        RewardId = reward.ValueKind == JsonValueKind.Object ? Text(reward, "id") : null,
                        RedemptionId = Text(evt, "id"),
                        Message = Text(evt, "user_input"),
                    }
                    : null;
            case AlertKind.HypeTrainStart:
            case AlertKind.HypeTrainEnd:
                return new AlertEvent(info.Kind, string.Empty) { Amount = Math.Max(1, Number(evt, "level") ?? 1) };
            case AlertKind.Charity:
                if (!evt.TryGetProperty("amount", out var amount) || amount.ValueKind != JsonValueKind.Object || Number(amount, "value") is not { } value) return null;
                var places = (int)Math.Clamp(Number(amount, "decimal_places") ?? 0, 0, 6);
                return new AlertEvent(AlertKind.Charity, Named(evt) ?? "Someone")
                {
                    Amount = value / (long)Math.Pow(10, places),
                    AmountText = AlertText.Money(value, places, Text(amount, "currency")),
                    Charity = Text(evt, "charity_name"),
                };
            default:
                return null;
        }
    }

    /// <summary>The viewer's display name, or their login when there's no display name.</summary>
    private static string? Named(JsonElement evt) =>
        Text(evt, "user_name") is { Length: > 0 } name ? name : Text(evt, "user_login") is { Length: > 0 } login ? login : null;

    private static string? SubscriptionText(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("subscription", out var subscription) && subscription.ValueKind == JsonValueKind.Object
            ? Text(subscription, name)
            : null;

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var text) ? text : null;
    }

    private static bool Flag(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
