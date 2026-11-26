using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>What kind of answer Twitch gave, or why there wasn't one.</summary>
internal enum TwitchReplyKind
{
    Ok,
    BadRequest,
    Unauthorized,
    Forbidden,
    NotFound,
    RateLimited,
    ServerError,

    /// <summary>No answer: no internet, Twitch couldn't be reached, or it took too long.</summary>
    Offline,

    /// <summary>An answer that isn't what Twitch's docs describe (a redirect, too big, or not the expected JSON).</summary>
    Unexpected,

    /// <summary>Nothing was sent: she isn't connected.</summary>
    NotConnected,

    /// <summary>Nothing more was sent: her sign-in ran out and couldn't be renewed, so she connects again.</summary>
    SignInLost,
}

internal static class TwitchReplyKindExtensions
{
    /// <summary>Twitch answered no (400, 401, 403 or 404): asking the same way again won't help.</summary>
    public static bool IsRefusal(this TwitchReplyKind kind) =>
        kind is TwitchReplyKind.BadRequest or TwitchReplyKind.Unauthorized or TwitchReplyKind.Forbidden or TwitchReplyKind.NotFound;
}

/// <summary>Twitch's rate-limit headers (Ratelimit-Limit, Ratelimit-Remaining, Ratelimit-Reset), when it sent them.</summary>
internal readonly record struct TwitchRateLimit(int? Limit, int? Remaining, DateTimeOffset? Reset);

/// <summary>Twitch's answer: the value when it's OK, or the status and Twitch's words for the problem.</summary>
internal sealed record TwitchReply<T>(
    TwitchReplyKind Kind,
    T? Value,
    int Status = 0,
    string? Message = null,
    string? Error = null,
    TwitchRateLimit RateLimit = default)
    where T : class
{
    public bool Ok => Kind == TwitchReplyKind.Ok && Value is not null;

    /// <summary>Twitch's "message" or "error" has these words (ignoring case).</summary>
    public bool Says(string words) =>
        (Message?.Contains(words, StringComparison.OrdinalIgnoreCase) ?? false)
        || (Error?.Contains(words, StringComparison.OrdinalIgnoreCase) ?? false);

    public static TwitchReply<T> Of(TwitchReplyKind kind) => new(kind, null);
}

/// <summary>Twitch's reply to "start a sign-in". The device code is a secret between the app and Twitch.</summary>
internal sealed record TwitchDeviceCode(string DeviceCode, string UserCode, string VerificationUri, TimeSpan ExpiresIn, TimeSpan Interval)
{
    public override string ToString() => $"device code for {ExpiresIn.TotalSeconds:0} s";
}

internal sealed record TwitchTokens(string AccessToken, string RefreshToken, IReadOnlyList<string> Scopes)
{
    public override string ToString() => "Twitch tokens";
}

/// <summary>What /oauth2/validate says about a token.</summary>
internal sealed record TwitchTokenInfo(string ClientId, string UserId, string? Login, IReadOnlyList<string> Scopes, TimeSpan ExpiresIn)
{
    public override string ToString() => $"token for {Login ?? "?"}";
}

/// <param name="Listed">Twitch lists her stream as live (it can take a minute after she goes live).</param>
internal sealed record TwitchStream(bool Listed, int Viewers);

internal sealed record TwitchChannelInfo(string Title);

/// <summary>Twitch's answer to a new EventSub subscription: its id, whether it's enabled, and what it cost.</summary>
internal sealed record TwitchEventSubscription(string Id, string Status, int Cost, int TotalCost, int MaxTotalCost);

internal sealed record TwitchReward(string Id, string Title, int Cost, bool Enabled, bool Paused, int? CooldownSeconds, bool SkipRequestQueue);

internal sealed record TwitchRewards(IReadOnlyList<TwitchReward> Items);

internal sealed record TwitchPendingRedemptions(bool Any);

internal sealed record TwitchRewardDetails(string Title, int Cost, int? CooldownSeconds);

/// <summary>An answer with nothing in it (204 No Content, or 200 from revoke).</summary>
internal sealed class TwitchDone
{
    public static readonly TwitchDone Value = new();

    private TwitchDone()
    {
    }
}

internal static class TwitchWaits
{
    /// <summary>How long Twitch's rate-limit headers ask to wait (until Ratelimit-Reset), kept between min and max.</summary>
    public static TimeSpan UntilReset(TwitchRateLimit limit, DateTimeOffset now, TimeSpan min, TimeSpan max)
    {
        var wait = limit.Reset is { } reset ? reset - now : min;
        return wait < min ? min : wait > max ? max : wait;
    }
}

/// <summary>Who she's signed in as, and the tokens. Kept in memory; never printed.</summary>
internal sealed record TwitchSession(string ClientId, string UserId, string? Login, string AccessToken, string RefreshToken)
{
    public override string ToString() => $"Twitch session for {Login ?? "?"}";
}

/// <summary>
/// Twitch's official API, exactly as its docs describe it: the sign-in server (id.twitch.tv/oauth2) and Helix
/// (api.twitch.tv/helix). Nothing else: no redirects are followed, every request has a time limit, and answers are capped.
/// Never logs tokens, the device code or the Client ID.
/// </summary>
internal sealed class TwitchApi : IDisposable
{
    /// <summary>The only permission asked for: changing her stream title. Reading her viewer count needs none.</summary>
    internal const string Scopes = "channel:manage:broadcast";

    internal const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";

    private const int MaxUserCodeLength = 32;
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);
    private const string DefaultActivateUri = "https://www.twitch.tv/activate";

    private readonly TwitchApiOptions _options;
    private readonly ILogger<TwitchApi> _logger;
    private readonly HttpClient _http;
    private long _sent;

    public TwitchApi(TwitchApiOptions options, ILogger<TwitchApi> logger, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _logger = logger;
        _http = new HttpClient(handler ?? CreateHandler(options.Timeout), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    /// <summary>Requests sent to Twitch so far (for checks).</summary>
    internal long Sent => Interlocked.Read(ref _sent);

    /// <summary>The app's handler: Twitch can't redirect it anywhere, and no cookies are kept.</summary>
    internal static SocketsHttpHandler CreateHandler(TimeSpan timeout) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = timeout,
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        MaxResponseHeadersLength = 64,
    };

    /// <summary>Starts a sign-in (Device Code Grant Flow): POST /oauth2/device with client_id and scopes.</summary>
    public Task<TwitchReply<TwitchDeviceCode>> StartDeviceAsync(string clientId, CancellationToken cancellationToken) =>
        StartDeviceAsync(clientId, Scopes, cancellationToken);

    /// <param name="scopes">The permissions to ask her for, space-separated (see <see cref="Alerts.TwitchScopes.Join"/>).</param>
    public Task<TwitchReply<TwitchDeviceCode>> StartDeviceAsync(string clientId, string scopes, CancellationToken cancellationToken) =>
        SendAsync("device", Form(Id("oauth2/device"), ("client_id", clientId), ("scopes", scopes)), ReadDeviceCode, cancellationToken);

    /// <summary>Asks whether she has approved the sign-in yet: POST /oauth2/token with the device code.</summary>
    public Task<TwitchReply<TwitchTokens>> PollDeviceTokenAsync(string clientId, string deviceCode, CancellationToken cancellationToken) =>
        PollDeviceTokenAsync(clientId, deviceCode, Scopes, cancellationToken);

    /// <param name="scopes">The same permissions the sign-in was started with.</param>
    public Task<TwitchReply<TwitchTokens>> PollDeviceTokenAsync(string clientId, string deviceCode, string scopes, CancellationToken cancellationToken) =>
        SendAsync(
            "token",
            Form(Id("oauth2/token"), ("client_id", clientId), ("scopes", scopes), ("device_code", deviceCode), ("grant_type", DeviceGrant)),
            ReadTokens,
            cancellationToken);

    /// <summary>Renews the sign-in: POST /oauth2/token with the refresh token (one use only) and no client secret.</summary>
    public Task<TwitchReply<TwitchTokens>> RefreshAsync(string clientId, string refreshToken, CancellationToken cancellationToken) =>
        SendAsync(
            "refresh",
            Form(Id("oauth2/token"), ("client_id", clientId), ("grant_type", "refresh_token"), ("refresh_token", refreshToken)),
            ReadTokens,
            cancellationToken);

    /// <summary>Checks the sign-in is still good, and who it's for: GET /oauth2/validate with "Authorization: OAuth".</summary>
    public Task<TwitchReply<TwitchTokenInfo>> ValidateAsync(string accessToken, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Id("oauth2/validate"));
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);
        return SendAsync("validate", request, ReadTokenInfo, cancellationToken);
    }

    /// <summary>Takes the sign-in back on Twitch's side: POST /oauth2/revoke with client_id and the access token.</summary>
    public Task<TwitchReply<TwitchDone>> RevokeAsync(string clientId, string accessToken, CancellationToken cancellationToken) =>
        SendAsync("revoke", Form(Id("oauth2/revoke"), ("client_id", clientId), ("token", accessToken)), static _ => TwitchDone.Value, cancellationToken);

    /// <summary>Her stream, if Twitch lists it as live: GET /helix/streams?user_id=.</summary>
    public Task<TwitchReply<TwitchStream>> GetStreamAsync(TwitchSession session, CancellationToken cancellationToken) =>
        SendAsync("streams", Helix(HttpMethod.Get, "helix/streams?user_id=", session), ReadStream, cancellationToken);

    /// <summary>Her channel's title (works when she isn't live too): GET /helix/channels?broadcaster_id=.</summary>
    public Task<TwitchReply<TwitchChannelInfo>> GetChannelAsync(TwitchSession session, CancellationToken cancellationToken) =>
        SendAsync("channels", Helix(HttpMethod.Get, "helix/channels?broadcaster_id=", session), ReadChannel, cancellationToken);

    /// <summary>Changes only her title: PATCH /helix/channels?broadcaster_id= with {"title": ...}. Twitch answers 204.</summary>
    public Task<TwitchReply<TwitchDone>> UpdateTitleAsync(TwitchSession session, string title, CancellationToken cancellationToken)
    {
        var request = Helix(HttpMethod.Patch, "helix/channels?broadcaster_id=", session);
        request.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["title"] = title }), Encoding.UTF8, "application/json");
        return SendAsync("update title", request, static _ => TwitchDone.Value, cancellationToken);
    }

    /// <summary>
    /// Asks Twitch to send one kind of event about her channel to an EventSub WebSocket session (0.12.0):
    /// POST /helix/eventsub/subscriptions. Twitch answers 202, or 409 when that subscription already exists.
    /// </summary>
    /// <param name="condition">Which channel, by Twitch's names for the fields (her own user ID in each).</param>
    public Task<TwitchReply<TwitchEventSubscription>> SubscribeEventAsync(
        TwitchSession session,
        string sessionId,
        string type,
        string version,
        IReadOnlyDictionary<string, string> condition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(condition);
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_options.ApiBase, "helix/eventsub/subscriptions"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.TryAddWithoutValidation("Client-Id", session.ClientId);
        var body = new Dictionary<string, object>
        {
            ["type"] = type,
            ["version"] = version,
            ["condition"] = condition,
            ["transport"] = new Dictionary<string, string> { ["method"] = "websocket", ["session_id"] = sessionId },
        };
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return SendAsync("subscribe " + type, request, ReadSubscription, cancellationToken);
    }

    /// <summary>
    /// Takes one EventSub subscription back, so Twitch stops sending that kind of event (0.12.0):
    /// DELETE /helix/eventsub/subscriptions?id=. Twitch answers 204, or 404 when there's no such subscription.
    /// </summary>
    /// <param name="id">The id Twitch gave when the subscription was created.</param>
    public Task<TwitchReply<TwitchDone>> DeleteEventSubscriptionAsync(TwitchSession session, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrEmpty(id);
        var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(_options.ApiBase, "helix/eventsub/subscriptions?id=" + Uri.EscapeDataString(id)));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.TryAddWithoutValidation("Client-Id", session.ClientId);
        return SendAsync("unsubscribe", request, static _ => TwitchDone.Value, cancellationToken);
    }

    /// <summary>Reads rewards this Client ID is allowed to manage.</summary>
    public Task<TwitchReply<TwitchRewards>> GetManageableRewardsAsync(TwitchSession session, CancellationToken cancellationToken)
    {
        var request = Helix(HttpMethod.Get, "helix/channel_points/custom_rewards?broadcaster_id=", session);
        request.RequestUri = new Uri(request.RequestUri!.AbsoluteUri + "&only_manageable_rewards=true");
        return SendAsync("read rewards", request, ReadRewards, cancellationToken, Math.Max(_options.MaxResponseBytes, 256 * 1024));
    }

    /// <summary>Reads every custom reward on her channel, including ones she made on Twitch herself.</summary>
    public Task<TwitchReply<TwitchRewards>> GetAllRewardsAsync(TwitchSession session, CancellationToken cancellationToken) =>
        SendAsync("read all rewards", Helix(HttpMethod.Get, "helix/channel_points/custom_rewards?broadcaster_id=", session), ReadRewards, cancellationToken, Math.Max(_options.MaxResponseBytes, 256 * 1024));

    /// <summary>Creates a disabled reward so it cannot be redeemed before its sound is saved locally.</summary>
    public Task<TwitchReply<TwitchReward>> CreateRewardAsync(TwitchSession session, TwitchRewardDetails details, CancellationToken cancellationToken)
    {
        ValidateRewardDetails(details);
        var request = Helix(HttpMethod.Post, "helix/channel_points/custom_rewards?broadcaster_id=", session);
        var body = RewardBody(details);
        body["is_enabled"] = false;
        body["should_redemptions_skip_request_queue"] = false;
        request.Content = JsonContent(body);
        return SendAsync("create reward", request, body => ReadReward(body) is { Enabled: false, SkipRequestQueue: false } reward ? reward : null, cancellationToken);
    }

    public Task<TwitchReply<TwitchReward>> UpdateRewardAsync(TwitchSession session, string id, TwitchRewardDetails details, CancellationToken cancellationToken)
    {
        ValidateRewardDetails(details);
        var request = RewardRequest(HttpMethod.Patch, session, id);
        request.Content = JsonContent(RewardBody(details));
        return SendAsync("update reward", request, body => ReadReward(body) is { } reward && reward.Id == id ? reward : null, cancellationToken);
    }

    public Task<TwitchReply<TwitchReward>> SetRewardAvailabilityAsync(TwitchSession session, string id, bool enabled, bool paused, CancellationToken cancellationToken)
    {
        var request = RewardRequest(HttpMethod.Patch, session, id);
        var body = new Dictionary<string, object> { ["is_enabled"] = enabled, ["is_paused"] = paused };
        if (enabled && !paused) body["should_redemptions_skip_request_queue"] = false;
        request.Content = JsonContent(body);
        return SendAsync("change reward availability", request, response => ReadReward(response) is { } reward
            && reward.Id == id && reward.Enabled == enabled && reward.Paused == paused
            && (!enabled || paused || !reward.SkipRequestQueue) ? reward : null, cancellationToken);
    }

    public Task<TwitchReply<TwitchDone>> DeleteRewardAsync(TwitchSession session, string id, CancellationToken cancellationToken) =>
        SendAsync("delete reward", RewardRequest(HttpMethod.Delete, session, id), static _ => TwitchDone.Value, cancellationToken);

    public Task<TwitchReply<TwitchPendingRedemptions>> HasUnfulfilledRedemptionsAsync(TwitchSession session, string rewardId, CancellationToken cancellationToken)
    {
        var request = RewardRequest(HttpMethod.Get, session, rewardId, "/redemptions");
        request.RequestUri = new Uri(request.RequestUri!.AbsoluteUri + "&status=UNFULFILLED&first=1");
        return SendAsync("check pending redemptions", request, body =>
            body is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? new TwitchPendingRedemptions(data.GetArrayLength() > 0) : null, cancellationToken);
    }

    public Task<TwitchReply<TwitchDone>> FulfillRedemptionAsync(TwitchSession session, string rewardId, string redemptionId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(redemptionId);
        var request = RewardRequest(HttpMethod.Patch, session, rewardId, "/redemptions");
        request.RequestUri = new Uri(request.RequestUri!.AbsoluteUri + "&id=" + Uri.EscapeDataString(redemptionId));
        request.Content = JsonContent(new Dictionary<string, object> { ["status"] = "FULFILLED" });
        return SendAsync("fulfill redemption", request, body => ReadFulfilledRedemption(body, rewardId, redemptionId), cancellationToken);
    }

    private HttpRequestMessage RewardRequest(HttpMethod method, TwitchSession session, string id, string suffix = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var request = Helix(method, "helix/channel_points/custom_rewards" + suffix + "?broadcaster_id=", session);
        var key = suffix.Length == 0 ? "id" : "reward_id";
        request.RequestUri = new Uri(request.RequestUri!.AbsoluteUri + "&" + key + "=" + Uri.EscapeDataString(id));
        return request;
    }

    private static void ValidateRewardDetails(TwitchRewardDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (string.IsNullOrWhiteSpace(details.Title) || details.Title.Length > 45)
            throw new ArgumentException("A reward name must be between 1 and 45 characters.", nameof(details));
        if (details.Cost is < 1 or > 1_000_000_000)
            throw new ArgumentOutOfRangeException(nameof(details), "A reward must cost between 1 and 1,000,000,000 points.");
        if (details.CooldownSeconds is < 60)
            throw new ArgumentOutOfRangeException(nameof(details), "A cooldown must be at least 60 seconds.");
    }

    private static Dictionary<string, object> RewardBody(TwitchRewardDetails details)
    {
        var body = new Dictionary<string, object>
        {
            ["title"] = details.Title.Trim(),
            ["cost"] = details.Cost,
            ["is_global_cooldown_enabled"] = details.CooldownSeconds.HasValue,
        };
        if (details.CooldownSeconds is { } cooldown) body["global_cooldown_seconds"] = cooldown;
        return body;
    }

    private static StringContent JsonContent(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    public void Dispose() => _http.Dispose();

    private Uri Id(string path) => new(_options.IdBase, path);

    private HttpRequestMessage Helix(HttpMethod method, string pathAndQuery, TwitchSession session)
    {
        var request = new HttpRequestMessage(method, new Uri(_options.ApiBase, pathAndQuery + Uri.EscapeDataString(session.UserId)));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.TryAddWithoutValidation("Client-Id", session.ClientId);
        return request;
    }

    private static HttpRequestMessage Form(Uri uri, params (string Name, string Value)[] fields) => new(HttpMethod.Post, uri)
    {
        Content = new FormUrlEncodedContent(fields.Select(static field => new KeyValuePair<string?, string?>(field.Name, field.Value))),
    };

    private async Task<TwitchReply<T>> SendAsync<T>(string what, HttpRequestMessage request, Func<JsonElement?, T?> read, CancellationToken cancellationToken, int? maxResponseBytes = null)
        where T : class
    {
        using (request)
        {
            Interlocked.Increment(ref _sent);
            using var deadline = new CancellationTokenSource(_options.Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            try
            {
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var limit = ReadRateLimit(response.Headers);
                var kind = Classify(status);
                var (tooBig, body) = await ReadJsonAsync(response, maxResponseBytes ?? _options.MaxResponseBytes, linked.Token).ConfigureAwait(false);
                if (tooBig)
                {
                    _logger.LogWarning("Twitch's answer to {Request} was too big, so it was ignored.", what);
                    return new(TwitchReplyKind.Unexpected, null, status, RateLimit: limit);
                }

                string? message = null, error = null;
                if (body is { ValueKind: JsonValueKind.Object } root)
                {
                    message = JsonRead.String(root, "message");
                    error = JsonRead.String(root, "error");
                }

                if (kind != TwitchReplyKind.Ok)
                {
                    _logger.LogDebug("Twitch answered {Status} to {Request}.", status, what);
                    return new(kind, null, status, message, error, limit);
                }

                T? value;
                try
                {
                    value = read(body);
                }
                catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException)
                {
                    value = null;
                }

                if (value is null)
                {
                    _logger.LogWarning("Twitch's answer to {Request} wasn't what its docs describe (status {Status}).", what, status);
                    return new(TwitchReplyKind.Unexpected, null, status, message, error, limit);
                }

                return new(TwitchReplyKind.Ok, value, status, message, error, limit);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("Twitch didn't answer {Request} in time.", what);
                return TwitchReply<T>.Of(TwitchReplyKind.Offline);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                _logger.LogDebug("Twitch couldn't be reached for {Request}: {Reason}", what, ex.GetType().Name);
                return TwitchReply<T>.Of(TwitchReplyKind.Offline);
            }
        }
    }

    private static TwitchReplyKind Classify(int status) => status switch
    {
        >= 200 and < 300 => TwitchReplyKind.Ok,
        400 => TwitchReplyKind.BadRequest,
        401 => TwitchReplyKind.Unauthorized,
        403 => TwitchReplyKind.Forbidden,
        404 => TwitchReplyKind.NotFound,
        429 => TwitchReplyKind.RateLimited,
        >= 500 and < 600 => TwitchReplyKind.ServerError,
        _ => TwitchReplyKind.Unexpected,
    };

    /// <summary>The answer's JSON, read in chunks up to the cap. Too big: true. Empty or not JSON: null.</summary>
    private static async Task<(bool TooBig, JsonElement? Json)> ReadJsonAsync(HttpResponseMessage response, int maxResponseBytes, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > maxResponseBytes) return (true, null);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > maxResponseBytes) return (true, null);
            bytes.Write(chunk, 0, read);
        }

        if (bytes.Length == 0) return (false, null);
        try
        {
            using var document = JsonDocument.Parse(new ReadOnlyMemory<byte>(bytes.GetBuffer(), 0, (int)bytes.Length));
            return (false, document.RootElement.Clone());
        }
        catch (JsonException)
        {
            return (false, null);
        }
    }

    private static TwitchRateLimit ReadRateLimit(HttpResponseHeaders headers)
    {
        DateTimeOffset? reset = Number(headers, "Ratelimit-Reset") is { } seconds && seconds is > 0 and < 253_402_300_799
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
        return new TwitchRateLimit(Small(Number(headers, "Ratelimit-Limit")), Small(Number(headers, "Ratelimit-Remaining")), reset);
    }

    private static long? Number(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values)
        && long.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    private static int? Small(long? number) => number is { } n && n <= int.MaxValue ? (int)n : null;

    private static TwitchDeviceCode? ReadDeviceCode(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root) return null;
        var device = JsonRead.String(root, "device_code");
        var user = JsonRead.String(root, "user_code")?.Trim();
        var expires = Seconds(root, "expires_in");
        if (string.IsNullOrWhiteSpace(device) || string.IsNullOrEmpty(user) || user.Length > MaxUserCodeLength || expires is null) return null;
        if (!user.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        var uri = JsonRead.String(root, "verification_uri");
        return new TwitchDeviceCode(
            device,
            user,
            string.IsNullOrWhiteSpace(uri) ? DefaultActivateUri : uri.Trim(),
            expires.Value,
            Seconds(root, "interval") is { } interval && interval > TimeSpan.Zero ? interval : DefaultInterval);
    }

    private static TwitchTokens? ReadTokens(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root) return null;
        var access = JsonRead.String(root, "access_token");
        var refresh = JsonRead.String(root, "refresh_token");
        if (string.IsNullOrWhiteSpace(access) || string.IsNullOrWhiteSpace(refresh)) return null;
        return new TwitchTokens(access, refresh, Strings(root, "scope"));
    }

    private static TwitchTokenInfo? ReadTokenInfo(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root) return null;
        var userId = TwitchNames.UserId(JsonRead.String(root, "user_id"));
        if (userId is null) return null;
        return new TwitchTokenInfo(
            JsonRead.String(root, "client_id") ?? string.Empty,
            userId,
            TwitchNames.Login(JsonRead.String(root, "login")),
            Strings(root, "scopes"),
            Seconds(root, "expires_in") ?? TimeSpan.Zero);
    }

    private static TwitchEventSubscription? ReadSubscription(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || JsonRead.String(item, "id") is not { Length: > 0 } id) continue;
            return new TwitchEventSubscription(id, JsonRead.String(item, "status") ?? string.Empty, JsonRead.Int(item, "cost") ?? 0, JsonRead.Int(root, "total_cost") ?? 0, JsonRead.Int(root, "max_total_cost") ?? 0);
        }

        return null;
    }

    private static TwitchRewards? ReadRewards(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        var rewards = new List<TwitchReward>();
        foreach (var item in data.EnumerateArray())
        {
            var reward = ParseReward(item);
            if (reward is null) return null;
            rewards.Add(reward);
        }

        return new TwitchRewards(rewards);
    }

    private static TwitchReward? ReadReward(JsonElement? json) =>
        ReadRewards(json) is { Items.Count: 1 } rewards ? rewards.Items[0] : null;

    private static TwitchReward? ParseReward(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || JsonRead.String(item, "id") is not { Length: > 0 } id
            || JsonRead.String(item, "title") is not { Length: > 0 } title
            || !item.TryGetProperty("cost", out var cost) || !cost.TryGetInt32(out var points) || points is < 1 or > 1_000_000_000
            || !item.TryGetProperty("is_enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !item.TryGetProperty("is_paused", out var paused) || paused.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !item.TryGetProperty("should_redemptions_skip_request_queue", out var skipQueue) || skipQueue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !item.TryGetProperty("global_cooldown_setting", out var cooldown) || cooldown.ValueKind != JsonValueKind.Object
            || !cooldown.TryGetProperty("is_enabled", out var cooldownEnabled) || cooldownEnabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
        int? seconds = null;
        if (cooldownEnabled.GetBoolean())
        {
            if (!cooldown.TryGetProperty("global_cooldown_seconds", out var value) || !value.TryGetInt32(out var parsed) || parsed < 1) return null;
            seconds = parsed;
        }

        return new TwitchReward(id, title, points, enabled.GetBoolean(), paused.GetBoolean(), seconds, skipQueue.GetBoolean());
    }

    private static TwitchDone? ReadFulfilledRedemption(JsonElement? json, string rewardId, string redemptionId)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array
            || data.GetArrayLength() != 1) return null;
        var item = data[0];
        return item.ValueKind == JsonValueKind.Object && JsonRead.String(item, "status") == "FULFILLED"
            && JsonRead.String(item, "id") == redemptionId
            && item.TryGetProperty("reward", out var reward) && reward.ValueKind == JsonValueKind.Object
            && JsonRead.String(reward, "id") == rewardId ? TwitchDone.Value : null;
    }

    private static TwitchStream? ReadStream(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (JsonRead.String(item, "type") is { Length: > 0 } type && !string.Equals(type, "live", StringComparison.Ordinal)) continue;
            if (item.TryGetProperty("viewer_count", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var viewers))
            {
                return new TwitchStream(true, Math.Max(0, viewers));
            }
        }

        return new TwitchStream(false, 0);
    }

    private static TwitchChannelInfo? ReadChannel(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
            {
                return new TwitchChannelInfo(title.GetString() ?? string.Empty);
            }
        }

        return null;
    }

    private static TimeSpan? Seconds(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var seconds)
        && seconds is >= 0 and <= 315_360_000
            ? TimeSpan.FromSeconds(seconds)
            : null;

    private static IReadOnlyList<string> Strings(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return [];
        var list = new List<string>();
        foreach (var entry in value.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } text) list.Add(text);
        }

        return list;
    }
}
