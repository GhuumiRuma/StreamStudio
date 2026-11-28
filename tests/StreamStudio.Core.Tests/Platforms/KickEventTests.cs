using System.Security.Cryptography;
using System.Text;
using StreamStudio.KickWebhook;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickEventTests
{
    [Theory]
    [InlineData("{\"broadcaster\":{\"user_id\":123},\"message_id\":\"m\",\"sender\":{\"username\":\"user\"},\"content\":\"hi\"}", "123", "chat.message.sent", "Deliver")]
    [InlineData("{\"broadcaster\":{\"user_id\":123}}", "123", "chat.message.sent", "Invalid")]
    [InlineData("{\"broadcaster\":{\"user_id\":124}}", "123", "chat.message.sent", "WrongChannel")]
    [InlineData("{\"broadcaster\":{\"user_id\":\"123\"}}", "123", "chat.message.sent", "Invalid")]
    [InlineData("[]", "123", "chat.message.sent", "Invalid")]
    [InlineData("{", "123", "chat.message.sent", "Invalid")]
    [InlineData("{\"broadcaster\":{\"user_id\":123}}", "", "chat.message.sent", "NotConfigured")]
    [InlineData("{}", "123", "channel.followed", "Ignore")]
    public void Only_delivers_signed_chat_for_the_configured_channel(
        string text, string channel, string eventType, string expected)
    {
        using var key = RSA.Create(2048);
        const string id = "message-id";
        const string timestamp = "2026-01-01T00:00:00Z";
        var body = Encoding.UTF8.GetBytes(text);
        var signed = Encoding.UTF8.GetBytes($"{id}.{timestamp}.{text}");
        var signature = Convert.ToBase64String(key.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        var now = DateTimeOffset.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, KickEvent.Check(id, timestamp, signature, eventType, "1", body, channel, key, now).ToString());
        Assert.Equal(KickEventDecision.Unauthorized, KickEvent.Check(id, timestamp, "bad", eventType, "1", body, channel, key, now));
    }

    [Theory]
    [InlineData("2026-01-01T00:00:00Z", "Deliver")]
    [InlineData("2025-12-31T23:50:00Z", "Deliver")]
    [InlineData("2025-12-31T23:49:59Z", "Ignore")]
    [InlineData("2026-01-01T00:02:00Z", "Deliver")]
    [InlineData("2026-01-01T00:02:01Z", "Invalid")]
    [InlineData("2026-01-01T00:00:00.123456789Z", "Deliver")]
    [InlineData("2026-01-01T01:00:00+01:00", "Deliver")]
    [InlineData("2026-01-01 00:00:00Z", "Invalid")]
    [InlineData("2026-01-01T00:00:00", "Invalid")]
    public void Checks_the_signed_delivery_timestamp(string timestamp, string expected)
    {
        using var key = RSA.Create(2048);
        const string id = "message-id";
        const string text = "{\"broadcaster\":{\"user_id\":123},\"message_id\":\"m\",\"sender\":{\"username\":\"user\"},\"content\":\"hi\"}";
        var body = Encoding.UTF8.GetBytes(text);
        var signature = Convert.ToBase64String(key.SignData(
            Encoding.UTF8.GetBytes($"{id}.{timestamp}.{text}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(expected, KickEvent.Check(id, timestamp, signature, "chat.message.sent", "1", body, "123", key, now).ToString());
    }
}
