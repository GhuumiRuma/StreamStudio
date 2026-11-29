using System.Security.Cryptography;
using System.Text;
using StreamStudio.KickWebhook;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickSignatureTests
{
    [Fact]
    public void Checks_the_exact_headers_and_raw_body()
    {
        using var key = RSA.Create(2048);
        const string messageId = "01TEST";
        const string timestamp = "2026-01-01T00:00:00Z";
        var body = Encoding.UTF8.GetBytes("{\"content\":\"hi\"}");
        var signed = Encoding.UTF8.GetBytes($"{messageId}.{timestamp}.{{\"content\":\"hi\"}}");
        var signature = Convert.ToBase64String(key.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        Assert.True(KickSignature.Verify(messageId, timestamp, body, signature, key));
        Assert.False(KickSignature.Verify("other", timestamp, body, signature, key));
        Assert.False(KickSignature.Verify(messageId, "2026-01-02T00:00:00Z", body, signature, key));
        Assert.False(KickSignature.Verify(messageId, timestamp, Encoding.UTF8.GetBytes("{ \"content\":\"hi\"}"), signature, key));
        Assert.False(KickSignature.Verify(messageId, timestamp, body, "not-base64", key));
        using var otherKey = RSA.Create(2048);
        Assert.False(KickSignature.Verify(messageId, timestamp, body, signature, otherKey));
    }
}
