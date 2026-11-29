using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamStudio.KickWebhook;

internal sealed class KickPublicKey(HttpClient client)
{
    private const int MaxResponseBytes = 32 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _key;
    private DateTimeOffset _expires;

    public async Task<string> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_key is not null && DateTimeOffset.UtcNow < _expires) return _key;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var response = await client.GetAsync(
                "https://api.kick.com/public/v1/public-key", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new InvalidDataException("Kick's public key response is too large.");

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                    throw new InvalidDataException("Kick's public key response is too large.");
                buffer.Write(chunk, 0, read);
            }

            var result = JsonSerializer.Deserialize<KeyResponse>(buffer.ToArray());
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
