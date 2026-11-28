using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Globalization;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Platforms.YouTube;

internal sealed record YouTubeTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt)
{
    public override string ToString() => "YouTube tokens";
}

public sealed class YouTubeApiException(HttpStatusCode? status = null) : Exception
{
    internal HttpStatusCode? Status { get; } = status;
}

internal sealed class YouTubeApi : IDisposable
{
    private const int MaxBytes = 256 * 1024;
    private readonly HttpClient _http;
    private readonly ISecretRegistry _masker;
    private readonly TimeProvider _time;

    public YouTubeApi(ISecretRegistry masker, TimeProvider time)
        : this(masker, time, new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
    }

    internal YouTubeApi(ISecretRegistry masker, TimeProvider time, HttpMessageHandler handler)
    {
        _masker = masker;
        _time = time;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    internal Task<YouTubeTokens> ExchangeAsync(string clientId, string secret, Uri redirect, string verifier, string code, CancellationToken ct) =>
        TokenAsync(new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = clientId, ["client_secret"] = secret,
            ["redirect_uri"] = redirect.AbsoluteUri, ["code_verifier"] = verifier, ["code"] = code,
        }, null, ct);

    internal Task<YouTubeTokens> RefreshAsync(string clientId, string secret, string refresh, CancellationToken ct) =>
        TokenAsync(new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["client_secret"] = secret,
            ["refresh_token"] = refresh,
        }, refresh, ct);

    private async Task<YouTubeTokens> TokenAsync(Dictionary<string, string> fields, string? existingRefresh, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(fields),
        };
        using var json = await SendAsync(request, ct).ConfigureAwait(false);
        var root = json.RootElement;
        var access = Text(root, "access_token");
        var refresh = Text(root, "refresh_token") ?? existingRefresh;
        if (root.ValueKind != JsonValueKind.Object || !ValidToken(access) || !ValidToken(refresh)
            || !root.TryGetProperty("expires_in", out var expires)
            || !int.TryParse(expires.ToString(), out var seconds) || seconds <= 0 || seconds > 31_536_000)
            throw new YouTubeApiException();
        _masker.Register(access!);
        _masker.Register(refresh!);
        return new(access!, refresh!, _time.GetUtcNow().AddSeconds(seconds));
    }

    internal async Task<string> ChannelNameAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var json = await SendAsync(request, ct).ConfigureAwait(false);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array
            || items.GetArrayLength() != 1 || items[0].ValueKind != JsonValueKind.Object
            || !items[0].TryGetProperty("snippet", out var snippet)
            || Text(snippet, "title") is not { Length: > 0 } name)
            throw new YouTubeApiException();
        return name;
    }

    internal async Task RevokeAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/revoke")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }),
        };
        using var ignored = await SendAsync(request, ct, allowEmpty: true).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<YouTubeBroadcast>> BroadcastsAsync(string token, CancellationToken ct)
    {
        var result = new List<YouTubeBroadcast>();
        foreach (var status in new[] { "active", "upcoming" })
        {
            string? page = null;
            var pages = 0;
            do
            {
                if (++pages > 20) throw new YouTubeApiException();
                var url = "https://www.googleapis.com/youtube/v3/liveBroadcasts?part=snippet%2Cstatus&broadcastType=all&maxResults=50&broadcastStatus=" + status
                    + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
                using var request = Authorized(HttpMethod.Get, url, token);
                using var json = await SendAsync(request, ct).ConfigureAwait(false);
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items)
                    || items.ValueKind != JsonValueKind.Array) throw new YouTubeApiException();
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || Text(item, "id") is not { Length: > 0 } id
                        || !item.TryGetProperty("snippet", out var snippet)
                        || Text(snippet, "title") is not { } title) throw new YouTubeApiException();
                    var chatId = Text(snippet, "liveChatId");
                    result.Add(new(id, title, status == "active", chatId));
                }
                page = Text(root, "nextPageToken");
            } while (!string.IsNullOrEmpty(page));
        }
        return result.DistinctBy(static broadcast => broadcast.Id, StringComparer.Ordinal).ToArray();
    }

    internal async Task<YouTubeVideo> VideoAsync(string token, string id, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get,
            "https://www.googleapis.com/youtube/v3/videos?part=snippet%2CliveStreamingDetails&id=" + Uri.EscapeDataString(id), token);
        using var json = await SendAsync(request, ct).ConfigureAwait(false);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() != 1
            || items[0].ValueKind != JsonValueKind.Object || !items[0].TryGetProperty("snippet", out var snippet)
            || snippet.ValueKind != JsonValueKind.Object || Text(snippet, "title") is not { } title
            || Text(snippet, "categoryId") is not { Length: > 0 }) throw new YouTubeApiException();
        int? viewers = null;
        if (items[0].TryGetProperty("liveStreamingDetails", out var details)
            && Text(details, "concurrentViewers") is { } count
            && long.TryParse(count, out var number) && number >= 0)
            viewers = (int)Math.Min(int.MaxValue, number);
        return new(title, viewers, snippet.Clone());
    }

    internal async Task UpdateTitleAsync(string token, string id, string title, CancellationToken ct)
    {
        var video = await VideoAsync(token, id, ct).ConfigureAwait(false);
        var snippet = new JsonObject { ["title"] = title };
        foreach (var name in new[] { "description", "categoryId", "tags", "defaultLanguage", "defaultAudioLanguage" })
        {
            if (video.Snippet.TryGetProperty(name, out var value)) snippet[name] = JsonNode.Parse(value.GetRawText());
        }
        var body = new JsonObject { ["id"] = id, ["snippet"] = snippet };
        using var request = Authorized(HttpMethod.Put, "https://www.googleapis.com/youtube/v3/videos?part=snippet", token);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var ignored = await SendAsync(request, ct).ConfigureAwait(false);
    }

    internal async Task<YouTubeChatPage> ChatAsync(string token, string chatId, string? page, CancellationToken ct)
    {
        var url = "https://www.googleapis.com/youtube/v3/liveChat/messages?part=snippet%2CauthorDetails&maxResults=200&liveChatId="
            + Uri.EscapeDataString(chatId) + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
        using var request = Authorized(HttpMethod.Get, url, token);
        using var json = await SendAsync(request, ct, maxBytes: 2 * 1024 * 1024).ConfigureAwait(false);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array || Text(root, "nextPageToken") is not { Length: > 0 } next
            || !root.TryGetProperty("pollingIntervalMillis", out var interval) || interval.ValueKind != JsonValueKind.Number
            || !interval.TryGetInt32(out var milliseconds) || milliseconds <= 0) throw new YouTubeApiException();
        var messages = new List<ChatMessage>();
        var deletions = new List<ChatDeletion>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("snippet", out var snippet)
                || snippet.ValueKind != JsonValueKind.Object) continue;
            var type = Text(snippet, "type");
            if (type == "tombstone" && Text(item, "id") is { } deleted)
            {
                deletions.Add(new ChatDeletion(deleted, null, false, ChatPlatform.YouTube));
                continue;
            }
            if (type == "messageDeletedEvent" && snippet.TryGetProperty("messageDeletedDetails", out var removed)
                && Text(removed, "deletedMessageId") is { Length: > 0 } removedId)
            {
                deletions.Add(new ChatDeletion(removedId, null, false, ChatPlatform.YouTube));
                continue;
            }
            if (type == "userBannedEvent" && snippet.TryGetProperty("userBannedDetails", out var ban)
                && ban.ValueKind == JsonValueKind.Object && ban.TryGetProperty("bannedUserDetails", out var banned)
                && Text(banned, "channelId") is { } bannedId)
            {
                deletions.Add(new ChatDeletion(null, bannedId, false, ChatPlatform.YouTube));
                continue;
            }
            if (type != "textMessageEvent" || Text(item, "id") is not { Length: > 0 } id
                || Text(snippet, "authorChannelId") is not { Length: > 0 } authorId
                || Text(snippet, "displayMessage") is not { Length: > 0 } text
                || !item.TryGetProperty("authorDetails", out var author)
                || Text(author, "displayName") is not { Length: > 0 } name
                || id.Length > 256 || authorId.Length > 256 || name.Length > 128 || text.Length > 4096
                || !DateTimeOffset.TryParse(Text(snippet, "publishedAt"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp)) continue;
            var badges = new List<string>();
            if (IsTrue(author, "isChatOwner")) badges.Add("broadcaster");
            if (IsTrue(author, "isChatModerator")) badges.Add("moderator");
            if (IsTrue(author, "isChatSponsor")) badges.Add("subscriber");
            messages.Add(new(id, authorId, name, null, [new ChatFragment(text)], badges, false, timestamp, ChatPlatform.YouTube));
        }
        return new(next, TimeSpan.FromMilliseconds(Math.Max(30_000, milliseconds)), messages, deletions,
            Text(root, "offlineAt") is not null);
    }

    private static bool IsTrue(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken ct, bool allowEmpty = false, int maxBytes = MaxBytes)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new YouTubeApiException(response.StatusCode);
            if (response.Content.Headers.ContentLength > maxBytes) throw new YouTubeApiException();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + count > maxBytes) throw new YouTubeApiException();
                buffer.Write(chunk, 0, count);
            }
            return allowEmpty ? JsonDocument.Parse("{}") : JsonDocument.Parse(buffer.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new YouTubeApiException(); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            throw new YouTubeApiException();
        }
    }

    private static bool ValidToken(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 16384 && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl);

    private static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public void Dispose() => _http.Dispose();
}
