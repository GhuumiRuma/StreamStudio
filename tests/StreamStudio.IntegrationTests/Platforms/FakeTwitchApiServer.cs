using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Platforms.Twitch;
using HttpMediaType = System.Net.Http.Headers.MediaTypeHeaderValue;

namespace StreamStudio.IntegrationTests.Platforms;

/// <summary>
/// A strict stand-in for Twitch's API on 127.0.0.1:19700-19799, for the end-to-end checks of 0.11.0's viewer count and
/// stream title and 0.12.0's alerts. It answers the way Twitch's docs describe: the Device Code Grant Flow for a public
/// client, refreshing, validating and revoking (id.twitch.tv), and Get Streams, Get Channel Information, Modify Channel
/// Information and Create EventSub Subscription (api.twitch.tv/helix). It refuses any request whose fields or headers
/// don't match the docs and notes it in <see cref="Violations"/>, because a stand-in that took anything couldn't catch a
/// wrong field name. The app is pointed at it with STREAMSTUDIO_TEST_TWITCH_API_URL, so nothing ever reaches Twitch. Its
/// notes name fields, never their values.
/// </summary>
internal sealed class FakeTwitchApiServer : IAsyncDisposable
{
    public const int FirstPort = 19700;
    public const int LastPort = 19799;

    /// <summary>A made-up Client ID in Twitch's format, standing in for the one she pastes from her own app.</summary>
    public const string ClientId = "fakeclientid0123456789abcd";

    /// <summary>Another made-up app, so a sign-in made for one Client ID can't be used with another.</summary>
    public const string OtherClientId = "otherfakeclient0123456789";

    public const string UserId = "424242";
    public const string Login = "cozyfakestreamer";
    public const string UserCode = "QJKT7RMX";
    public const string VerificationUri = "https://www.twitch.tv/activate?public=true&device-code=" + UserCode;
    public const string FirstTitle = "Cozy WoW evening";
    public const string Scopes = "channel:manage:broadcast";
    public const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";

    /// <summary>The start of every device code it hands out, for finding one where it mustn't be.</summary>
    public const string DeviceCodePrefix = "fake-device-code-7f3a9c2e5b";

    /// <summary>The start of every access token it hands out.</summary>
    public const string AccessPrefix = "fakeaccess";

    /// <summary>The start of every refresh token it hands out.</summary>
    public const string RefreshPrefix = "fakerefresh";

    private const string FormType = "application/x-www-form-urlencoded";
    private const int MaxBody = 64 * 1024;
    private const int TitleLimit = 140;

    // Each request's fields, in ordinal order, exactly as Twitch's docs list them.
    private static readonly string[] DeviceFields = ["client_id", "scopes"];
    private static readonly string[] TokenFields = ["client_id", "device_code", "grant_type", "scopes"];
    private static readonly string[] RefreshFields = ["client_id", "grant_type", "refresh_token"];
    private static readonly string[] RevokeFields = ["client_id", "token"];
    private static readonly string[] SubscriptionFields = ["condition", "transport", "type", "version"];
    private static readonly string[] WebSocketTransportFields = ["method", "session_id"];

    /// <summary>
    /// The EventSub types Stream Studio may ask for: the version it reads, the permission Twitch's docs say each needs
    /// (null: none), and its condition's fields.
    /// </summary>
    private static readonly Dictionary<string, (string Version, string? Scope, string[] Condition)> EventTypes = new(StringComparer.Ordinal)
    {
        ["channel.follow"] = ("2", "moderator:read:followers", ["broadcaster_user_id", "moderator_user_id"]),
        ["channel.subscribe"] = ("1", "channel:read:subscriptions", ["broadcaster_user_id"]),
        ["channel.subscription.gift"] = ("1", "channel:read:subscriptions", ["broadcaster_user_id"]),
        ["channel.subscription.message"] = ("1", "channel:read:subscriptions", ["broadcaster_user_id"]),
        ["channel.cheer"] = ("1", "bits:read", ["broadcaster_user_id"]),
        ["channel.raid"] = ("1", null, ["to_broadcaster_user_id"]),
        ["channel.channel_points_custom_reward_redemption.add"] = ("1", "channel:read:redemptions", ["broadcaster_user_id"]),
        ["channel.hype_train.begin"] = ("2", "channel:read:hype_train", ["broadcaster_user_id"]),
        ["channel.hype_train.end"] = ("2", "channel:read:hype_train", ["broadcaster_user_id"]),
        ["channel.charity_campaign.donate"] = ("1", "channel:read:charity", ["broadcaster_user_id"]),
    };

    private readonly Lock _gate = new();
    private readonly List<FakeTwitchApiRequest> _requests = [];
    private readonly List<string> _violations = [];
    private readonly List<string> _titleUpdates = [];
    private readonly List<FakeTwitchSubscription> _subscriptions = [];
    private readonly Dictionary<string, FakeDevice> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeGrant> _byAccess = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeGrant> _byRefresh = new(StringComparer.Ordinal);
    private Func<string, bool>? _openSession;
    private WebApplication? _app;
    private int _codes;
    private int _grants;
    private int _issued;
    private int _revoked;
    private int _pending;
    private int _interval = 1;
    private bool _approved;
    private string _askedScopes = Scopes;
    private bool _streamListed;
    private int _viewers;
    private string _title = FirstTitle;

    private FakeTwitchApiServer(int port)
    {
        Port = port;
        Uri = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/"));
    }

    public int Port { get; }

    /// <summary>The address to give the app in STREAMSTUDIO_TEST_TWITCH_API_URL.</summary>
    public Uri Uri { get; }

    /// <summary>How long, in seconds, it tells the app to wait between asking whether the code was approved (Twitch says 5).</summary>
    public int DeviceInterval
    {
        get { lock (_gate) return _interval; }
        set { lock (_gate) _interval = value; }
    }

    /// <summary>Whether Get Streams lists her stream (Twitch can take a minute to list a new one).</summary>
    public bool StreamListed
    {
        get { lock (_gate) return _streamListed; }
        set { lock (_gate) _streamListed = value; }
    }

    public int Viewers
    {
        get { lock (_gate) return _viewers; }
        set { lock (_gate) _viewers = value; }
    }

    /// <summary>Her channel's title, as Twitch has it.</summary>
    public string Title
    {
        get { lock (_gate) return _title; }
        set { lock (_gate) _title = value; }
    }

    /// <summary>
    /// The permissions a sign-in must ask for, exactly as Twitch takes them (space-separated); an approved code grants
    /// them. Only the stream title's unless a test turns alerts on (0.12.0).
    /// </summary>
    public string AskedScopes
    {
        get { lock (_gate) return _askedScopes; }
        set { lock (_gate) _askedScopes = value; }
    }

    /// <summary>
    /// Whether a session is open on the stand-in EventSub server (<see cref="FakeTwitchEventSubServer.IsOpen"/>): Twitch
    /// turns down a subscription for a session that isn't. Null takes any session.
    /// </summary>
    public Func<string, bool>? OpenSession
    {
        get { lock (_gate) return _openSession; }
        set { lock (_gate) _openSession = value; }
    }

    /// <summary>Every EventSub subscription it accepted, in order.</summary>
    public IReadOnlyList<FakeTwitchSubscription> Subscriptions
    {
        get { lock (_gate) return [.. _subscriptions]; }
    }

    /// <summary>Every request it got, in order.</summary>
    public IReadOnlyList<FakeTwitchApiRequest> Requests
    {
        get { lock (_gate) return [.. _requests]; }
    }

    /// <summary>What was wrong with requests it refused (field and header names only, never their values).</summary>
    public IReadOnlyList<string> Violations
    {
        get { lock (_gate) return [.. _violations]; }
    }

    /// <summary>Every title it was asked to change to, in order.</summary>
    public IReadOnlyList<string> TitleUpdates
    {
        get { lock (_gate) return [.. _titleUpdates]; }
    }

    /// <summary>How many times it said the code wasn't approved yet (authorization_pending).</summary>
    public int PendingAnswers
    {
        get { lock (_gate) return _pending; }
    }

    /// <summary>How many sign-ins it handed out through the device flow or a renewal.</summary>
    public int Issued
    {
        get { lock (_gate) return _issued; }
    }

    /// <summary>How many sign-ins it took back (revoke).</summary>
    public int Revoked
    {
        get { lock (_gate) return _revoked; }
    }

    /// <summary>Starts it on the first free port from <see cref="FirstPort"/> to <see cref="LastPort"/>.</summary>
    public static async Task<FakeTwitchApiServer> StartAsync()
    {
        for (var port = FirstPort; port <= LastPort; port++)
        {
            var listenPort = port;
            var server = new FakeTwitchApiServer(listenPort);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, listenPort));
            builder.Logging.ClearProviders();
            var app = builder.Build();
            ((IApplicationBuilder)app).Run(server.HandleAsync);
            try
            {
                await app.StartAsync().ConfigureAwait(false);
                server._app = app;
                return server;
            }
            catch (IOException)
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException(string.Create(
            CultureInfo.InvariantCulture,
            $"No free port for the stand-in Twitch API between {FirstPort} and {LastPort}."));
    }

    /// <summary>She approves the code on Twitch: the next time the app asks with an unused code, it gets a sign-in.</summary>
    public void Approve()
    {
        lock (_gate) _approved = true;
    }

    /// <summary>A sign-in for <see cref="ClientId"/>, as if she had connected before (to save before the app starts).</summary>
    /// <param name="scopes">The permissions she approved then (the stream title's when null).</param>
    public (string Access, string Refresh) Grant(string[]? scopes = null)
    {
        lock (_gate)
        {
            var grant = GrantLocked(ClientId);
            if (scopes is not null) grant.Granted = scopes;
            return (grant.Access, grant.Refresh);
        }
    }

    /// <summary>How many requests went to one endpoint: device, token, refresh, validate, revoke, streams, channels, update or eventsub.</summary>
    public int Count(string endpoint)
    {
        lock (_gate) return _requests.Count(request => string.Equals(request.Endpoint, endpoint, StringComparison.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not { } app) return;
        _app = null;
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(stop.Token).ConfigureAwait(false);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        string? body;
        try
        {
            body = await ReadBodyAsync(request, context.RequestAborted).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            lock (_gate) _violations.Add($"{request.Method} {request.Path}: the body is over 64 KB");
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var call = Read(request, body);
        Answer answer;
        lock (_gate) answer = AnswerLocked(call);
        await WriteAsync(context.Response, answer, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>The request's body as text, or null when it has none.</summary>
    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var hasBody = request.ContentLength is > 0
            || request.Headers.ContainsKey("Transfer-Encoding")
            || request.Headers.ContainsKey("Content-Type");
        if (!hasBody) return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaxBody) throw new InvalidDataException("The request's body is over 64 KB.");
            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static Call Read(HttpRequest request, string? body)
    {
        var authorizations = request.Headers["Authorization"];
        string? scheme = null;
        string? credential = null;
        if (authorizations.Count > 0 && authorizations[0] is { Length: > 0 } authorization)
        {
            var space = authorization.IndexOf(' ', StringComparison.Ordinal);
            scheme = space < 0 ? authorization : authorization[..space];
            credential = space < 0 ? null : authorization[(space + 1)..];
        }

        var clientIds = request.Headers["Client-Id"];
        string? mediaType = null;
        string? charset = null;
        if (request.ContentType is { Length: > 0 } contentType && HttpMediaType.TryParse(contentType, out var parsed))
        {
            mediaType = parsed.MediaType;
            charset = parsed.CharSet;
        }

        return new Call(
            request.Method,
            request.Path.Value ?? string.Empty,
            request.QueryString.Value ?? string.Empty,
            mediaType,
            charset,
            authorizations.Count,
            scheme,
            credential,
            clientIds.Count,
            clientIds.Count > 0 ? clientIds[0] : null,
            body);
    }

    private Answer AnswerLocked(Call call)
    {
        var endpoint = EndpointOf(call);
        _requests.Add(new FakeTwitchApiRequest(endpoint, call.Method, call.Path, DateTimeOffset.UtcNow));
        return endpoint switch
        {
            "device" => DeviceLocked(call),
            "token" => TokenLocked(call),
            "refresh" => RefreshLocked(call),
            "validate" => ValidateLocked(call),
            "revoke" => RevokeLocked(call),
            "streams" => StreamsLocked(call),
            "channels" => ChannelsLocked(call),
            "update" => UpdateLocked(call),
            "rewards" => RewardsLocked(call),
            "eventsub" => SubscribeLocked(call),
            _ => RefuseLocked(endpoint, StatusCodes.Status404NotFound, [$"Twitch has no {call.Method} {call.Path}"]),
        };
    }

    private static string EndpointOf(Call call) => (call.Method, call.Path) switch
    {
        ("POST", "/oauth2/device") => "device",
        ("POST", "/oauth2/token") => SaysRefresh(call.Body) ? "refresh" : "token",
        ("GET", "/oauth2/validate") => "validate",
        ("POST", "/oauth2/revoke") => "revoke",
        ("GET", "/helix/streams") => "streams",
        ("GET", "/helix/channels") => "channels",
        ("PATCH", "/helix/channels") => "update",
        ("GET", "/helix/channel_points/custom_rewards") => "rewards",
        ("POST", "/helix/eventsub/subscriptions") => "eventsub",
        _ => "unknown",
    };

    private static bool SaysRefresh(string? body) =>
        body is not null && body.Split('&').Any(field => string.Equals(field, "grant_type=refresh_token", StringComparison.Ordinal));

    /// <summary>POST /oauth2/device: client_id and scopes (plural) give a code for her to approve.</summary>
    private Answer DeviceLocked(Call call)
    {
        var problems = new List<string>();
        var form = CheckForm(call, DeviceFields, problems);
        if (problems.Count > 0) return RefuseLocked("device", StatusCodes.Status400BadRequest, problems);
        var clientId = form["client_id"];
        if (!Registered(clientId)) return Said(StatusCodes.Status400BadRequest, "invalid client");
        var device = new FakeDevice(clientId, DeviceCodePrefix + (++_codes).ToString(CultureInfo.InvariantCulture));
        _devices[device.Code] = device;
        return Reply(StatusCodes.Status200OK, new JsonObject
        {
            ["device_code"] = device.Code,
            ["expires_in"] = 1800,
            ["interval"] = _interval,
            ["user_code"] = UserCode,
            ["verification_uri"] = VerificationUri,
        });
    }

    /// <summary>POST /oauth2/token with the device grant: "authorization_pending" (in "message") until she approves.</summary>
    private Answer TokenLocked(Call call)
    {
        var problems = new List<string>();
        var form = CheckForm(call, TokenFields, problems);
        if (form.TryGetValue("grant_type", out var grantType) && !string.Equals(grantType, DeviceGrant, StringComparison.Ordinal))
        {
            problems.Add($"grant_type must be {DeviceGrant}");
        }

        if (problems.Count > 0) return RefuseLocked("token", StatusCodes.Status400BadRequest, problems);
        if (!_devices.TryGetValue(form["device_code"], out var device)
            || device.Used
            || !string.Equals(device.ClientId, form["client_id"], StringComparison.Ordinal))
        {
            return Said(StatusCodes.Status400BadRequest, "invalid device code");
        }

        if (!_approved)
        {
            _pending++;
            return Said(StatusCodes.Status400BadRequest, "authorization_pending");
        }

        _approved = false;
        device.Used = true;
        _issued++;
        var approved = GrantLocked(device.ClientId);
        approved.Granted = _askedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Reply(StatusCodes.Status200OK, Tokens(approved));
    }

    /// <summary>POST /oauth2/token with grant_type=refresh_token: a public client's refresh token works once.</summary>
    private Answer RefreshLocked(Call call)
    {
        var problems = new List<string>();
        var form = CheckForm(call, RefreshFields, problems);
        if (problems.Count > 0) return RefuseLocked("refresh", StatusCodes.Status400BadRequest, problems);
        if (!_byRefresh.TryGetValue(form["refresh_token"], out var old)
            || !old.Valid
            || !string.Equals(old.ClientId, form["client_id"], StringComparison.Ordinal))
        {
            return Reply(StatusCodes.Status400BadRequest, new JsonObject { ["error"] = "Bad Request", ["status"] = 400, ["message"] = "Invalid refresh token" });
        }

        old.Valid = false;
        _issued++;
        var renewed = GrantLocked(old.ClientId);
        renewed.Granted = old.Granted;
        return Reply(StatusCodes.Status200OK, Tokens(renewed));
    }

    /// <summary>GET /oauth2/validate with "Authorization: OAuth" and nothing else.</summary>
    private Answer ValidateLocked(Call call)
    {
        var problems = new List<string>();
        if (call.Authorizations != 1 || !string.Equals(call.Scheme, "OAuth", StringComparison.Ordinal) || string.IsNullOrEmpty(call.Credential))
        {
            problems.Add("validate needs one \"Authorization: OAuth\" header with the access token");
        }

        if (call.ClientIds > 0) problems.Add("validate doesn't take a Client-Id header");
        if (call.Query.Length > 0) problems.Add("validate doesn't take a query");
        if (call.Body is not null) problems.Add("validate doesn't take a body");
        if (problems.Count > 0) return RefuseLocked("validate", StatusCodes.Status401Unauthorized, problems);
        if (!_byAccess.TryGetValue(call.Credential!, out var grant) || !grant.Valid) return Said(StatusCodes.Status401Unauthorized, "invalid access token");
        return Reply(StatusCodes.Status200OK, new JsonObject
        {
            ["client_id"] = grant.ClientId,
            ["login"] = Login,
            ["scopes"] = ScopeList(grant),
            ["user_id"] = UserId,
            ["expires_in"] = 14400,
        });
    }

    /// <summary>POST /oauth2/revoke: client_id and token; the sign-in and its refresh token stop working.</summary>
    private Answer RevokeLocked(Call call)
    {
        var problems = new List<string>();
        var form = CheckForm(call, RevokeFields, problems);
        if (problems.Count > 0) return RefuseLocked("revoke", StatusCodes.Status400BadRequest, problems);
        var clientId = form["client_id"];
        if (!Registered(clientId)) return Said(StatusCodes.Status404NotFound, "client does not exist");
        if (!_byAccess.TryGetValue(form["token"], out var grant) || !grant.Valid) return Said(StatusCodes.Status400BadRequest, "Invalid token");
        if (!string.Equals(grant.ClientId, clientId, StringComparison.Ordinal)) return Said(StatusCodes.Status403Forbidden, "invalid client");
        grant.Valid = false;
        _revoked++;
        return new Answer(StatusCodes.Status200OK, null, RateLimit: false);
    }

    /// <summary>GET /helix/streams?user_id=: her stream while Twitch lists it, else an empty list.</summary>
    private Answer StreamsLocked(Call call)
    {
        if (HelixRefusalLocked("streams", call, "?user_id=" + UserId, takesBody: false) is { } refused) return refused;
        var data = _streamListed ? new JsonArray(StreamItemLocked()) : new JsonArray();
        return Reply(StatusCodes.Status200OK, new JsonObject { ["data"] = data, ["pagination"] = new JsonObject() }, rateLimit: true);
    }

    /// <summary>GET /helix/channel_points/custom_rewards?broadcaster_id=&amp;only_manageable_rewards=true: she has made no rewards here.</summary>
    private Answer RewardsLocked(Call call)
    {
        if (HelixRefusalLocked("rewards", call, "?broadcaster_id=" + UserId + "&only_manageable_rewards=true", takesBody: false) is { } refused) return refused;
        return Reply(StatusCodes.Status200OK, new JsonObject { ["data"] = new JsonArray() }, rateLimit: true);
    }

    /// <summary>GET /helix/channels?broadcaster_id=: her channel, whether she's live or not.</summary>
    private Answer ChannelsLocked(Call call)
    {
        if (HelixRefusalLocked("channels", call, "?broadcaster_id=" + UserId, takesBody: false) is { } refused) return refused;
        var channel = new JsonObject
        {
            ["broadcaster_id"] = UserId,
            ["broadcaster_login"] = Login,
            ["broadcaster_name"] = Login,
            ["broadcaster_language"] = "en",
            ["game_id"] = "18122",
            ["game_name"] = "World of Warcraft",
            ["title"] = _title,
            ["delay"] = 0,
            ["tags"] = new JsonArray("Cozy"),
            ["content_classification_labels"] = new JsonArray(),
            ["is_branded_content"] = false,
        };
        return Reply(StatusCodes.Status200OK, new JsonObject { ["data"] = new JsonArray(channel) }, rateLimit: true);
    }

    /// <summary>PATCH /helix/channels?broadcaster_id= with only {"title": ...} as JSON: 204 No Content.</summary>
    private Answer UpdateLocked(Call call)
    {
        if (HelixRefusalLocked("update", call, "?broadcaster_id=" + UserId, takesBody: true) is { } refused) return refused;
        var problems = new List<string>();
        if (!string.Equals(call.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)) problems.Add("the body must be application/json");
        if (call.Charset is not null && !string.Equals(call.Charset, "utf-8", StringComparison.OrdinalIgnoreCase)) problems.Add("the body must be UTF-8");
        var title = ReadTitle(call.Body, problems);
        if (problems.Count > 0 || title is null) return RefuseLocked("update", StatusCodes.Status400BadRequest, problems, rateLimit: true);
        var length = title.EnumerateRunes().Count();
        if (length is 0 or > TitleLimit || !string.Equals(title, title.Trim(), StringComparison.Ordinal) || title.Any(char.IsControl))
        {
            _violations.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"update: a title Stream Studio should never send ({length} characters; it must be 1 to {TitleLimit}, trimmed, with no control characters)"));
            return Said(StatusCodes.Status400BadRequest, "The title is invalid.", rateLimit: true);
        }

        _title = title;
        _titleUpdates.Add(title);
        return new Answer(StatusCodes.Status204NoContent, null, RateLimit: true);
    }

    /// <summary>
    /// POST /helix/eventsub/subscriptions for a WebSocket session (Create EventSub Subscription): exactly type, version,
    /// condition and transport as JSON, a type and version Stream Studio reads, a condition naming only her channel, and
    /// only the transport's method and session_id. Twitch answers 403 without the permission the type needs, 400 for a
    /// session that isn't open and 409 when the session already has that type; otherwise 202 Accepted.
    /// </summary>
    private Answer SubscribeLocked(Call call)
    {
        if (HelixRefusalLocked("eventsub", call, string.Empty, takesBody: true) is { } refused) return refused;
        var problems = new List<string>();
        if (!string.Equals(call.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)) problems.Add("the body must be application/json");
        if (call.Charset is not null && !string.Equals(call.Charset, "utf-8", StringComparison.OrdinalIgnoreCase)) problems.Add("the body must be UTF-8");
        var asked = ReadSubscription(call.Body, problems);
        if (problems.Count > 0 || asked is null) return RefuseLocked("eventsub", StatusCodes.Status400BadRequest, problems, rateLimit: true);

        var known = EventTypes[asked.Type];
        if (known.Scope is { } scope && !_byAccess[call.Credential!].Granted.Contains(scope, StringComparer.Ordinal))
        {
            return Reply(StatusCodes.Status403Forbidden, new JsonObject { ["error"] = "Forbidden", ["status"] = 403, ["message"] = "subscription missing proper authorization" }, rateLimit: true);
        }

        if (_openSession is { } open && !open(asked.SessionId))
        {
            return Said(StatusCodes.Status400BadRequest, "websocket transport session does not exist or has already disconnected", rateLimit: true);
        }

        if (_subscriptions.Any(s => string.Equals(s.Type, asked.Type, StringComparison.Ordinal) && string.Equals(s.SessionId, asked.SessionId, StringComparison.Ordinal)))
        {
            return Reply(StatusCodes.Status409Conflict, new JsonObject { ["error"] = "Conflict", ["status"] = 409, ["message"] = "subscription already exists" }, rateLimit: true);
        }

        _subscriptions.Add(asked);
        var condition = new JsonObject();
        foreach (var field in known.Condition) condition[field] = UserId;
        var subscription = new JsonObject
        {
            ["id"] = "fake-subscription-" + _subscriptions.Count.ToString(CultureInfo.InvariantCulture),
            ["status"] = "enabled",
            ["type"] = asked.Type,
            ["version"] = asked.Version,
            ["condition"] = condition,
            ["created_at"] = "2026-11-01T17:00:00.000000000Z",
            ["transport"] = new JsonObject { ["method"] = "websocket", ["session_id"] = asked.SessionId, ["connected_at"] = "2026-11-01T17:00:00.000000000Z" },
            ["cost"] = 0,
        };
        return Reply(StatusCodes.Status202Accepted, new JsonObject
        {
            ["data"] = new JsonArray(subscription),
            ["total"] = _subscriptions.Count,
            ["total_cost"] = 0,
            ["max_total_cost"] = 10,
        }, rateLimit: true);
    }

    /// <summary>A Create EventSub Subscription body, checked against Twitch's docs; null (and the problems noted) when it's wrong.</summary>
    private static FakeTwitchSubscription? ReadSubscription(string? body, List<string> problems)
    {
        if (string.IsNullOrEmpty(body))
        {
            problems.Add("the body must be {\"type\", \"version\", \"condition\", \"transport\"}");
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add("the body must be a JSON object");
                return null;
            }

            if (!SameFields(root, SubscriptionFields, "the body", problems)) return null;
            var type = root.GetProperty("type");
            var version = root.GetProperty("version");
            if (type.ValueKind != JsonValueKind.String || version.ValueKind != JsonValueKind.String)
            {
                problems.Add("type and version must be text");
                return null;
            }

            var name = type.GetString()!;
            if (!EventTypes.TryGetValue(name, out var known))
            {
                problems.Add("type isn't an event Stream Studio reads");
                return null;
            }

            if (!string.Equals(version.GetString(), known.Version, StringComparison.Ordinal)) problems.Add($"{name} must be version {known.Version}");
            var condition = root.GetProperty("condition");
            if (condition.ValueKind != JsonValueKind.Object)
            {
                problems.Add("condition must be an object");
            }
            else if (SameFields(condition, known.Condition, $"{name}'s condition", problems)
                && condition.EnumerateObject().Any(field => field.Value.ValueKind != JsonValueKind.String || !string.Equals(field.Value.GetString(), UserId, StringComparison.Ordinal)))
            {
                problems.Add($"{name}'s condition must name only her own channel");
            }

            var transport = root.GetProperty("transport");
            if (transport.ValueKind != JsonValueKind.Object)
            {
                problems.Add("transport must be an object");
                return null;
            }

            if (!SameFields(transport, WebSocketTransportFields, "transport", problems)) return null;
            var method = transport.GetProperty("method");
            var session = transport.GetProperty("session_id");
            if (method.ValueKind != JsonValueKind.String || !string.Equals(method.GetString(), "websocket", StringComparison.Ordinal)) problems.Add("transport's method must be websocket");
            if (session.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(session.GetString())) problems.Add("transport's session_id must be the WebSocket session's id");
            return problems.Count > 0 ? null : new FakeTwitchSubscription(name, known.Version, session.GetString()!, DateTimeOffset.UtcNow);
        }
        catch (JsonException)
        {
            problems.Add("the body isn't JSON");
            return null;
        }
    }

    /// <summary>Whether a JSON object has exactly these fields (each once); notes it when it doesn't.</summary>
    private static bool SameFields(JsonElement element, string[] fields, string what, List<string> problems)
    {
        var names = element.EnumerateObject().Select(static property => property.Name).Order(StringComparer.Ordinal).ToArray();
        if (Enumerable.SequenceEqual(names, fields.Order(StringComparer.Ordinal), StringComparer.Ordinal)) return true;
        problems.Add($"{what} must have exactly {string.Join(", ", fields)}, not {string.Join(", ", names)}");
        return false;
    }

    /// <summary>
    /// Checks a Helix request's headers and address the way Twitch's docs describe them; null when they're right. An
    /// access token Twitch doesn't know (or took back) gets Twitch's own 401, which isn't a mistake in the request.
    /// </summary>
    private Answer? HelixRefusalLocked(string endpoint, Call call, string query, bool takesBody)
    {
        var problems = new List<string>();
        if (call.Authorizations != 1 || !string.Equals(call.Scheme, "Bearer", StringComparison.Ordinal) || string.IsNullOrEmpty(call.Credential))
        {
            problems.Add("Helix needs one \"Authorization: Bearer\" header with the access token");
        }

        if (call.ClientIds != 1 || string.IsNullOrEmpty(call.ClientId)) problems.Add("Helix needs exactly one Client-Id header");
        if (problems.Count > 0) return RefuseLocked(endpoint, StatusCodes.Status401Unauthorized, problems, rateLimit: true);
        if (!_byAccess.TryGetValue(call.Credential!, out var grant) || !grant.Valid)
        {
            return Reply(StatusCodes.Status401Unauthorized, new JsonObject { ["error"] = "Unauthorized", ["status"] = 401, ["message"] = "Invalid OAuth token" }, rateLimit: true);
        }

        if (!string.Equals(grant.ClientId, call.ClientId, StringComparison.Ordinal))
        {
            return RefuseLocked(endpoint, StatusCodes.Status401Unauthorized, ["the Client-Id isn't the app the access token was made for"], rateLimit: true);
        }

        if (!string.Equals(call.Query, query, StringComparison.Ordinal)) problems.Add($"the address must end in exactly {query}");
        if (!takesBody && call.Body is not null) problems.Add("this request doesn't take a body");
        if (problems.Count > 0) return RefuseLocked(endpoint, StatusCodes.Status400BadRequest, problems, rateLimit: true);
        return null;
    }

    private JsonObject StreamItemLocked() => new()
    {
        ["id"] = "40001234567",
        ["user_id"] = UserId,
        ["user_login"] = Login,
        ["user_name"] = Login,
        ["game_id"] = "18122",
        ["game_name"] = "World of Warcraft",
        ["type"] = "live",
        ["title"] = _title,
        ["viewer_count"] = _viewers,
        ["started_at"] = "2026-10-24T03:00:00Z",
        ["language"] = "en",
        ["tags"] = new JsonArray("Cozy"),
        ["is_mature"] = false,
    };

    /// <summary>
    /// Checks a form request (device, token, refresh, revoke): the form type, nothing in the address or headers, exactly
    /// the fields the docs list, none empty, and scopes exactly as asked. Returns the fields it read.
    /// </summary>
    private Dictionary<string, string> CheckForm(Call call, string[] fields, List<string> problems)
    {
        if (!string.Equals(call.MediaType, FormType, StringComparison.OrdinalIgnoreCase)) problems.Add($"the body must be {FormType}");
        if (call.Query.Length > 0) problems.Add("the fields go in the body, not the address");
        if (call.Authorizations > 0) problems.Add("this request doesn't take an Authorization header");
        if (call.ClientIds > 0) problems.Add("this request takes client_id in the body, not a Client-Id header");
        var form = ParseForm(call.Body ?? string.Empty, problems);
        var names = form.Keys.Order(StringComparer.Ordinal).ToArray();
        if (!Enumerable.SequenceEqual(names, fields, StringComparer.Ordinal))
        {
            problems.Add($"the fields must be exactly {string.Join(", ", fields)}, not {string.Join(", ", names)}");
        }

        foreach (var (name, value) in form)
        {
            if (value.Length == 0) problems.Add($"{name} is empty");
        }

        if (form.TryGetValue("scopes", out var scopes) && !string.Equals(scopes, _askedScopes, StringComparison.Ordinal))
        {
            problems.Add($"scopes must be exactly {_askedScopes}");
        }

        return form;
    }

    private static Dictionary<string, string> ParseForm(string body, List<string> problems)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        if (body.Length == 0) return form;
        foreach (var pair in body.Split('&'))
        {
            var cut = pair.IndexOf('=', StringComparison.Ordinal);
            var name = WebUtility.UrlDecode(cut < 0 ? pair : pair[..cut]);
            var value = cut < 0 ? string.Empty : WebUtility.UrlDecode(pair[(cut + 1)..]);
            if (!form.TryAdd(name, value)) problems.Add($"the form sends {name} twice");
        }

        return form;
    }

    private static string? ReadTitle(string? body, List<string> problems)
    {
        if (string.IsNullOrEmpty(body))
        {
            problems.Add("the body must be {\"title\": ...}");
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add("the body must be a JSON object");
                return null;
            }

            var names = root.EnumerateObject().Select(property => property.Name).ToArray();
            if (names.Length != 1 || !string.Equals(names[0], "title", StringComparison.Ordinal))
            {
                problems.Add($"the body must have only \"title\", not {string.Join(", ", names)}");
                return null;
            }

            var title = root.GetProperty("title");
            if (title.ValueKind != JsonValueKind.String)
            {
                problems.Add("the title must be text");
                return null;
            }

            return title.GetString();
        }
        catch (JsonException)
        {
            problems.Add("the body isn't JSON");
            return null;
        }
    }

    // Stream Studio's own Client ID is registered too: it's what the app connects with until she pastes one of her own.
    private static bool Registered(string clientId) =>
        clientId is ClientId or OtherClientId || string.Equals(clientId, TwitchClientId.BuiltIn, StringComparison.Ordinal);

    private FakeGrant GrantLocked(string clientId)
    {
        var tail = (++_grants).ToString("D4", CultureInfo.InvariantCulture) + "ab12ab12ab12ab12";
        var grant = new FakeGrant(clientId, AccessPrefix + tail, RefreshPrefix + tail);
        _byAccess[grant.Access] = grant;
        _byRefresh[grant.Refresh] = grant;
        return grant;
    }

    private static JsonObject Tokens(FakeGrant grant) => new()
    {
        ["access_token"] = grant.Access,
        ["expires_in"] = 14400,
        ["refresh_token"] = grant.Refresh,
        ["scope"] = ScopeList(grant),
        ["token_type"] = "bearer",
    };

    private static JsonArray ScopeList(FakeGrant grant) => new([.. grant.Granted.Select(static scope => (JsonNode?)JsonValue.Create(scope))]);

    /// <summary>Twitch's usual error body: {"status": ..., "message": ...}.</summary>
    private static Answer Said(int status, string message, bool rateLimit = false) =>
        Reply(status, new JsonObject { ["status"] = status, ["message"] = message }, rateLimit);

    private static Answer Reply(int status, JsonNode body, bool rateLimit = false) => new(status, body.ToJsonString(), rateLimit);

    private Answer RefuseLocked(string endpoint, int status, List<string> problems, bool rateLimit = false)
    {
        foreach (var problem in problems) _violations.Add($"{endpoint}: {problem}");
        return Said(status, "fake: " + string.Join("; ", problems), rateLimit);
    }

    private static async Task WriteAsync(HttpResponse response, Answer answer, CancellationToken cancellationToken)
    {
        response.StatusCode = answer.Status;
        if (answer.RateLimit)
        {
            // Helix's rate-limit headers, as Twitch sends them with every answer.
            response.Headers["Ratelimit-Limit"] = "800";
            response.Headers["Ratelimit-Remaining"] = "799";
            response.Headers["Ratelimit-Reset"] = DateTimeOffset.UtcNow.AddSeconds(60).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }

        if (answer.Json is null)
        {
            if (answer.Status != StatusCodes.Status204NoContent) response.ContentLength = 0;
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(answer.Json);
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength = bytes.Length;
        await response.Body.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    private readonly record struct Answer(int Status, string? Json, bool RateLimit);

    private sealed record Call(
        string Method,
        string Path,
        string Query,
        string? MediaType,
        string? Charset,
        int Authorizations,
        string? Scheme,
        string? Credential,
        int ClientIds,
        string? ClientId,
        string? Body);

    private sealed class FakeGrant(string clientId, string access, string refresh)
    {
        public string ClientId { get; } = clientId;

        public string Access { get; } = access;

        public string Refresh { get; } = refresh;

        public bool Valid { get; set; } = true;

        /// <summary>The permissions she approved for this sign-in.</summary>
        public string[] Granted { get; set; } = [Scopes];
    }

    private sealed class FakeDevice(string clientId, string code)
    {
        public string ClientId { get; } = clientId;

        public string Code { get; } = code;

        public bool Used { get; set; }
    }
}

/// <summary>One request the stand-in for Twitch's API got: which endpoint (device, token, refresh, validate, revoke, streams, channels, update, eventsub or unknown), and when.</summary>
internal sealed record FakeTwitchApiRequest(string Endpoint, string Method, string Path, DateTimeOffset At);

/// <summary>An EventSub subscription the stand-in for Twitch's API accepted: its type and version, the WebSocket session it's for, and when.</summary>
internal sealed record FakeTwitchSubscription(string Type, string Version, string SessionId, DateTimeOffset At);
