using System.Security.Cryptography;
using System.Text;
using StreamStudio.Core.Platforms.Kick;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickAuthorizationTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Uri Callback = new("http://localhost:17342/auth/kick/callback");

    [Fact]
    public void Authorization_uses_PKCE_and_accepts_the_matching_state_only_once()
    {
        var authorization = KickAuthorization.Create("client-id", Callback, Now);
        var query = Query(authorization.Address);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(authorization.Verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Equal("https://id.kick.com/oauth/authorize", authorization.Address.GetLeftPart(UriPartial.Path));
        Assert.Equal(Callback.AbsoluteUri, query["redirect_uri"]);
        Assert.Equal("user:read channel:read channel:write", query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(challenge, query["code_challenge"]);
        Assert.False(authorization.TryConsume("wrong-state", Now));
        Assert.True(authorization.TryConsume(query["state"], Now));
        Assert.False(authorization.TryConsume(query["state"], Now));
        Assert.DoesNotContain(authorization.Verifier, authorization.ToString());
    }

    [Fact]
    public void Authorizations_are_random_and_expire()
    {
        var first = KickAuthorization.Create("client-id", Callback, Now);
        var second = KickAuthorization.Create("client-id", Callback, Now);
        var state = Query(first.Address)["state"];
        Assert.NotEqual(state, Query(second.Address)["state"]);
        Assert.NotEqual(first.Verifier, second.Verifier);
        Assert.False(first.TryConsume(state, Now.AddMinutes(10)));
    }

    [Theory]
    [InlineData("https://localhost:17342/auth/kick/callback")]
    [InlineData("http://example.com/auth/kick/callback")]
    [InlineData("http://localhost:17342/auth/kick/callback?x=1")]
    [InlineData("http://user@localhost:17342/auth/kick/callback")]
    public void Rejects_unsafe_redirects(string redirect)
    {
        Assert.Throws<ArgumentException>(() => KickAuthorization.Create("client-id", new Uri(redirect), Now));
    }

    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Select(static part => part.Split('=', 2))
        .ToDictionary(static part => Uri.UnescapeDataString(part[0]), static part => Uri.UnescapeDataString(part[1]));
}
