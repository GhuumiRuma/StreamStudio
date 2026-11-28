using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace StreamStudio.KickWebhook;

internal sealed class KickPublicKey(HttpClient client)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _key;
    private DateTimeOffset _expires;

    public async Task<string> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_key is not null && DateTimeOffset.UtcNow < _expires) return _key;
            using var response = await client.GetAsync("https://api.kick.com/public/v1/public-key", cancellationToken);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<KeyResponse>(cancellationToken);
            var key = result?.Data?.PublicKey;
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidDataException("Kick did not return a public key.");
            _key = key;
            _expires = DateTimeOffset.UtcNow.AddMinutes(1);
            return key;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record KeyResponse([property: JsonPropertyName("data")] KeyData? Data);
    private sealed record KeyData([property: JsonPropertyName("public_key")] string? PublicKey);
}
