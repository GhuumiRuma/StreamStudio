using System.Security.Cryptography;
using System.Text;
using StreamStudio.Core.Platforms.YouTube;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class YouTubeAuthorizationTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Uri Callback = new("http://127.0.0.1:17342/auth/youtube/callback");

    [Fact]
    public void Authorization_uses_PKCE_and_accepts_matching_state_only_once()
    {
        var auth = YouTubeAuthorization.Create("client-id", Callback, Now);
        var query = Query(auth.Address);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(auth.Verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", auth.Address.GetLeftPart(UriPartial.Path));
        Assert.Equal(Callback.AbsoluteUri, query["redirect_uri"]);
        Assert.Equal("https://www.googleapis.com/auth/youtube.force-ssl", query["scope"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(challenge, query["code_challenge"]);
        Assert.False(auth.TryConsume("wrong-state", Now));
        Assert.True(auth.TryConsume(query["state"], Now));
        Assert.False(auth.TryConsume(query["state"], Now));
        Assert.DoesNotContain(auth.Verifier, auth.ToString());
    }

    [Fact]
    public void Authorizations_are_random_and_expire()
    {
        var first = YouTubeAuthorization.Create("client-id", Callback, Now);
        var second = YouTubeAuthorization.Create("client-id", Callback, Now);
        Assert.NotEqual(first.State, second.State);
        Assert.NotEqual(first.Verifier, second.Verifier);
        Assert.False(first.TryConsume(first.State, Now.AddMinutes(10)));
    }

    [Theory]
    [InlineData("https://127.0.0.1:17342/auth/youtube/callback")]
    [InlineData("http://example.com/auth/youtube/callback")]
    [InlineData("http://127.0.0.1:17342/auth/youtube/callback?x=1")]
    [InlineData("http://user@127.0.0.1:17342/auth/youtube/callback")]
    public void Rejects_unsafe_redirects(string redirect)
    {
        Assert.Throws<ArgumentException>(() => YouTubeAuthorization.Create("client-id", new Uri(redirect), Now));
    }

    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Select(static part => part.Split('=', 2))
        .ToDictionary(static part => Uri.UnescapeDataString(part[0]), static part => Uri.UnescapeDataString(part[1]));
}
