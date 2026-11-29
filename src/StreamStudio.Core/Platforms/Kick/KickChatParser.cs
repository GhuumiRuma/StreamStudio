using System.Globalization;
using System.Text.Json;
using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Platforms.Kick;

internal static class KickChatParser
{
    public static ChatMessage? Parse(string json, TimeProvider time)
    {
        if (json.Length > 64 * 1024) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !Text(root, "message_id", out var id)
                || !root.TryGetProperty("sender", out var sender) || sender.ValueKind != JsonValueKind.Object
                || !Text(sender, "username", out var username)
                || !Text(root, "content", out var content)
                || id.Length > 256 || username.Length > 128 || content.Length > 4096) return null;

            var timestamp = time.GetUtcNow();
            if (root.TryGetProperty("created_at", out var created) && created.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(created.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                timestamp = parsed;
            return new ChatMessage(id, username, username, null, [new ChatFragment(content)], [], false, timestamp, ChatPlatform.Kick);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool Text(JsonElement element, string property, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(property, out var field) || field.ValueKind != JsonValueKind.String) return false;
        value = field.GetString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value);
    }
}
