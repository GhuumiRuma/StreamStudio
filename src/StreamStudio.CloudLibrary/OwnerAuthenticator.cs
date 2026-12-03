using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace StreamStudio.CloudLibrary;

/// <summary>Lets only one person in: the owner, signed in with Microsoft Entra to this app, asking for this API's own permission.
/// Anything else is refused before the library is touched.</summary>
internal sealed class OwnerAuthenticator(TokenValidationParameters parameters, string clientId, string ownerObjectId)
{
    internal const string RequiredScope = "Library.ReadWrite";
    private const int MaxTokenChars = 8 * 1024;

    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    public async Task CheckAsync(string? authorization)
    {
        const string prefix = "Bearer ";
        if (authorization is null || !authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new LibraryException(CloudProblemKind.SignInRequired, "Sign in to use your library.");
        var token = authorization[prefix.Length..].Trim();
        if (token.Length is 0 or > MaxTokenChars)
            throw new LibraryException(CloudProblemKind.SignInRequired, "Sign in to use your library.");

        TokenValidationResult result;
        try
        {
            result = await _handler.ValidateTokenAsync(token, parameters);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException or InvalidOperationException)
        {
            throw new LibraryException(CloudProblemKind.SignInRequired, "Sign in again to use your library.");
        }

        if (!result.IsValid) throw new LibraryException(CloudProblemKind.SignInRequired, "Sign in again to use your library.");

        var jwt = (JsonWebToken)result.SecurityToken;
        // A token for a person (a delegated scope) from this very app, and nobody else, even in the same tenant.
        var scopes = (jwt.TryGetClaim("scp", out var scp) ? scp.Value : "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var subject = jwt.TryGetClaim("oid", out var oid) ? oid.Value : null;
        var authorizedParty = jwt.TryGetClaim("azp", out var azp) ? azp.Value : null;
        if (!scopes.Contains(RequiredScope, StringComparer.Ordinal)
            || !string.Equals(subject, ownerObjectId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(authorizedParty, clientId, StringComparison.OrdinalIgnoreCase))
            throw new LibraryException(CloudProblemKind.NotAllowed, "This account can't use this library.");
    }
}
