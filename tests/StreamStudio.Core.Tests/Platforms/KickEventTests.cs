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

        Assert.Equal(expected, KickEvent.Check(id, timestamp, signature, eventType, "1", body, channel, key).ToString());
        Assert.Equal(KickEventDecision.Unauthorized, KickEvent.Check(id, timestamp, "bad", eventType, "1", body, channel, key));
    }
}
