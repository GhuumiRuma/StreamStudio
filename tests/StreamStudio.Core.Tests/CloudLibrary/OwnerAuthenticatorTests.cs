using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class OwnerAuthenticatorTests : IDisposable
{
    private const string Tenant = "11111111-1111-1111-1111-111111111111";
    private const string Client = "22222222-2222-2222-2222-222222222222";
    private const string Owner = "33333333-3333-3333-3333-333333333333";

    private readonly RSA _rsa = RSA.Create(2048);

    public void Dispose() => _rsa.Dispose();

    private OwnerAuthenticator Authenticator() => new(new TokenValidationParameters
    {
        IssuerSigningKey = new RsaSecurityKey(_rsa),
        ValidIssuer = $"https://login.microsoftonline.com/{Tenant}/v2.0",
        ValidAudiences = [Client, $"api://{Client}"],
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        RequireSignedTokens = true,
        ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
    }, Client, Owner);

    private string Token(string oid = Owner, string scope = "Library.ReadWrite", string azp = Client, string audience = Client,
        string issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0", TimeSpan? lifetime = null, RSA? key = null)
    {
        var now = DateTime.UtcNow;
        var life = lifetime ?? TimeSpan.FromMinutes(30);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = now - TimeSpan.FromHours(2),
            IssuedAt = now - TimeSpan.FromHours(2),
            Expires = now + life,
            Claims = new Dictionary<string, object> { ["oid"] = oid, ["scp"] = scope, ["azp"] = azp },
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(key ?? _rsa), SecurityAlgorithms.RsaSha256)
        });
    }

    [Fact]
    public async Task The_owner_with_the_library_scope_is_let_in() =>
        await Authenticator().CheckAsync($"Bearer {Token()}");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic abc")]
    [InlineData("Bearer ")]
    [InlineData("Bearer not-a-token")]
    public async Task Missing_or_malformed_credentials_need_sign_in(string? header)
    {
        var ex = await Assert.ThrowsAsync<LibraryException>(() => Authenticator().CheckAsync(header));
        Assert.Equal(CloudProblemKind.SignInRequired, ex.Kind);
    }

    [Fact]
    public async Task A_token_signed_with_another_key_or_expired_or_for_another_audience_or_issuer_is_refused()
    {
        using var other = RSA.Create(2048);
        foreach (var token in new[]
        {
            Token(key: other),
            Token(lifetime: TimeSpan.FromHours(-1)),
            Token(audience: "someone-else"),
            Token(issuer: "https://login.microsoftonline.com/other/v2.0")
        })
        {
            var ex = await Assert.ThrowsAsync<LibraryException>(() => Authenticator().CheckAsync($"Bearer {token}"));
            Assert.Equal(CloudProblemKind.SignInRequired, ex.Kind);
        }
    }

    [Fact]
    public async Task Another_person_another_app_or_a_missing_scope_is_not_allowed()
    {
        foreach (var token in new[]
        {
            Token(oid: "44444444-4444-4444-4444-444444444444"),
            Token(azp: "55555555-5555-5555-5555-555555555555"),
            Token(scope: "User.Read"),
            Token(scope: "Library.ReadWrite.All")
        })
        {
            var ex = await Assert.ThrowsAsync<LibraryException>(() => Authenticator().CheckAsync($"Bearer {token}"));
            Assert.Equal(CloudProblemKind.NotAllowed, ex.Kind);
        }
    }

    [Fact]
    public async Task An_unsigned_token_is_refused()
    {
        var unsigned = new JsonWebTokenHandler().CreateToken($$"""{"iss":"https://login.microsoftonline.com/{{Tenant}}/v2.0","aud":"{{Client}}","oid":"{{Owner}}","scp":"Library.ReadWrite","azp":"{{Client}}","exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}""");
        await Assert.ThrowsAsync<LibraryException>(() => Authenticator().CheckAsync($"Bearer {unsigned}"));
    }
}
