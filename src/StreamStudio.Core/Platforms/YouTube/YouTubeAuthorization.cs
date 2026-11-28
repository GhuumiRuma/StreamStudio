using System.Security.Cryptography;
using System.Text;

namespace StreamStudio.Core.Platforms.YouTube;

internal sealed class YouTubeAuthorization
{
    private readonly object _gate = new();
    private readonly string _state;
    private readonly DateTimeOffset _expiresAt;
    private bool _consumed;

    private YouTubeAuthorization(string state, string verifier, Uri address, DateTimeOffset expiresAt)
    {
        _state = state;
        Verifier = verifier;
        Address = address;
        _expiresAt = expiresAt;
    }

    internal Uri Address { get; }
    internal string State => _state;
    internal string Verifier { get; }

    internal static YouTubeAuthorization Create(string clientId, Uri redirectUri, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentNullException.ThrowIfNull(redirectUri);
        if (!redirectUri.IsAbsoluteUri || redirectUri.Scheme != Uri.UriSchemeHttp
            || !string.Equals(redirectUri.Host, "127.0.0.1", StringComparison.Ordinal)
            || !string.IsNullOrEmpty(redirectUri.Query) || !string.IsNullOrEmpty(redirectUri.Fragment)
            || !string.IsNullOrEmpty(redirectUri.UserInfo))
            throw new ArgumentException("The redirect must be an HTTP loopback address without a query or fragment.", nameof(redirectUri));

        var state = RandomValue();
        var verifier = RandomValue();
        var challenge = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var parameters = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri.AbsoluteUri,
            ["scope"] = "https://www.googleapis.com/auth/youtube.force-ssl",
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
        };
        var query = string.Join("&", parameters.Select(static pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        return new YouTubeAuthorization(state, verifier, new Uri("https://accounts.google.com/o/oauth2/v2/auth?" + query), now.AddMinutes(10));
    }

    internal bool TryConsume(string? state, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_consumed || now >= _expiresAt || state is null || state.Length != _state.Length) return false;
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(_state))) return false;
            _consumed = true;
            return true;
        }
    }

    public override string ToString() => "YouTube authorization";

    private static string RandomValue() => Encode(RandomNumberGenerator.GetBytes(32));
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
