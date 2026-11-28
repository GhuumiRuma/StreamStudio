using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Platforms.Kick;

internal sealed record KickTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt)
{
    public override string ToString() => "Kick tokens";
}

public sealed record KickCategory(long Id, string Name);

public sealed record KickChannelInfo(string Title, KickCategory? Category, bool IsLive, int Viewers);

internal sealed class KickApiException(HttpStatusCode? status = null) : Exception
{
    public HttpStatusCode? Status { get; } = status;
}

internal sealed class KickApi : IDisposable
{
    private const int MaxBytes = 256 * 1024;
    private readonly HttpClient _http;
    private readonly ISecretRegistry _masker;
    private readonly TimeProvider _time;

    public KickApi(ISecretRegistry masker, TimeProvider time)
        : this(masker, time, new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
    }

    internal KickApi(ISecretRegistry masker, TimeProvider time, HttpMessageHandler handler)
    {
        _masker = masker;
        _time = time;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    public Task<KickTokens> ExchangeAsync(string clientId, string secret, Uri redirect, string verifier, string code, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = clientId, ["client_secret"] = secret,
            ["redirect_uri"] = redirect.AbsoluteUri, ["code_verifier"] = verifier, ["code"] = code,
        }, ct);

    public Task<KickTokens> RefreshAsync(string clientId, string secret, string refresh, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["client_secret"] = secret, ["refresh_token"] = refresh,
        }, ct);

    private async Task<KickTokens> TokenAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://id.kick.com/oauth/token")
        {
            Content = new FormUrlEncodedContent(fields),
        };
        using var json = await SendAsync(request, ct).ConfigureAwait(false);
        var root = json.RootElement;
        var access = Text(root, "access_token");
        var refresh = Text(root, "refresh_token");
        if (access is null || refresh is null || access.Length > 16384 || refresh.Length > 16384
            || access.Any(char.IsWhiteSpace) || refresh.Any(char.IsWhiteSpace)
            || access.Any(char.IsControl) || refresh.Any(char.IsControl)
            || !root.TryGetProperty("expires_in", out var expires)
            || !int.TryParse(expires.ToString(), out var seconds) || seconds <= 0 || seconds > 31_536_000)
            throw new KickApiException();
        _masker.Register(access);
        _masker.Register(refresh);
        return new(access, refresh, _time.GetUtcNow().AddSeconds(seconds));
    }

    public async Task<string> UserAsync(string token, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, "https://api.kick.com/public/v1/users", token);
        using var json = await SendAsync(request, ct).ConfigureAwait(false);
        var first = First(json.RootElement);
        return Text(first, "name") ?? throw new KickApiException();
    }

    public async Task<KickChannelInfo> ChannelAsync(string token, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, "https://api.kick.com/public/v1/channels", token);
        using var json = await SendAsync(request, ct).ConfigureAwait(false);
        var item = First(json.RootElement);
        var title = Text(item, "stream_title", allowEmpty: true) ?? throw new KickApiException();
        KickCategory? category = null;
        if (item.TryGetProperty("category", out var cat) && cat.ValueKind == JsonValueKind.Object)
            category = ParseCategory(cat);
        if (!item.TryGetProperty("stream", out var stream) || stream.ValueKind != JsonValueKind.Object
            || !stream.TryGetProperty("is_live", out var live) || live.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !stream.TryGetProperty("viewer_count", out var count) || count.ValueKind != JsonValueKind.Number
            || !count.TryGetInt32(out var viewers) || viewers < 0)
            throw new KickApiException();
        return new(title, category, live.GetBoolean(), viewers);
    }

    public async Task<IReadOnlyList<KickCategory>> CategoriesAsync(string token, string search, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get,
            "https://api.kick.com/public/v2/categories?limit=25&name=" + Uri.EscapeDataString(search), token);
        using var json = await SendAsync(request, ct).ConfigureAwait(false);
        if (json.RootElement.ValueKind != JsonValueKind.Object
            || !json.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new KickApiException();
        var results = new List<KickCategory>();
        foreach (var item in data.EnumerateArray())
        {
            var category = ParseCategory(item);
            if (category is null) throw new KickApiException();
            results.Add(category);
        }
        return results;
    }

    public async Task UpdateAsync(string token, string? title, long? categoryId, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Patch, "https://api.kick.com/public/v1/channels", token);
        var values = new Dictionary<string, object>();
        if (title is not null) values["stream_title"] = title;
        if (categoryId is not null) values["category_id"] = categoryId.Value;
        request.Content = new StringContent(JsonSerializer.Serialize(values), Encoding.UTF8, "application/json");
        using var ignored = await SendAsync(request, ct, allowEmpty: true).ConfigureAwait(false);
    }

    public async Task RevokeAsync(string token, string hint, CancellationToken ct)
    {
        var url = "https://id.kick.com/oauth/revoke?token=" + Uri.EscapeDataString(token) + "&token_hint_type=" + hint;
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent([]) };
        using var ignored = await SendAsync(request, ct, allowEmpty: true).ConfigureAwait(false);
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken ct, bool allowEmpty = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new KickApiException(response.StatusCode);
            if (response.Content.Headers.ContentLength > MaxBytes) throw new KickApiException();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + count > MaxBytes) throw new KickApiException();
                buffer.Write(chunk, 0, count);
            }
            if (allowEmpty) return JsonDocument.Parse("{}");
            return JsonDocument.Parse(buffer.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new KickApiException(); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            throw new KickApiException();
        }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static JsonElement First(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() != 1
            || data[0].ValueKind != JsonValueKind.Object) throw new KickApiException();
        return data[0];
    }

    private static KickCategory? ParseCategory(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id)
        && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var number) && number > 0 && Text(item, "name") is { } name
            ? new(number, name) : null;

    private static string? Text(JsonElement item, string key, bool allowEmpty = false)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var value)
            || value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString();
        return text is not null && (allowEmpty || !string.IsNullOrWhiteSpace(text)) ? text : null;
    }

    public void Dispose() => _http.Dispose();
}
