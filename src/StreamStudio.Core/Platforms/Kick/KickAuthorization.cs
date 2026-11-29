using System.Security.Cryptography;
using System.Text;

namespace StreamStudio.Core.Platforms.Kick;

/// <summary>One short-lived authorization request, including its private PKCE verifier.</summary>
internal sealed class KickAuthorization
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly object _gate = new();
    private readonly string _state;
    private readonly DateTimeOffset _expiresAt;
    private bool _consumed;

    private KickAuthorization(string state, string verifier, Uri address, DateTimeOffset expiresAt)
    {
        _state = state;
        Verifier = verifier;
        Address = address;
        _expiresAt = expiresAt;
    }

    internal Uri Address { get; }

    internal string State => _state;

    internal string Verifier { get; }

    internal static KickAuthorization Create(string clientId, Uri redirectUri, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentNullException.ThrowIfNull(redirectUri);
        if (!redirectUri.IsAbsoluteUri || redirectUri.Scheme != Uri.UriSchemeHttp
            || !string.Equals(redirectUri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(redirectUri.Query) || !string.IsNullOrEmpty(redirectUri.Fragment)
            || !string.IsNullOrEmpty(redirectUri.UserInfo))
        {
            throw new ArgumentException("The redirect must be an HTTP localhost URL without a query or fragment.", nameof(redirectUri));
        }

        var state = RandomValue();
        var verifier = RandomValue();
        var challenge = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var parameters = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri.AbsoluteUri,
            ["scope"] = "user:read channel:read channel:write",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
        };
        var query = string.Join("&", parameters.Select(static pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        return new KickAuthorization(state, verifier, new Uri("https://id.kick.com/oauth/authorize?" + query), now + Lifetime);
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

    public override string ToString() => "Kick authorization";

    private static string RandomValue() => Encode(RandomNumberGenerator.GetBytes(32));

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
