using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// A clock that only moves when a test moves it. It lists the timers waiting on it, and fires them in order on the
/// test's thread with no synchronization context, so the code they wake runs to its next wait before the test goes on.
/// </summary>
internal sealed class WatchedTime : TimeProvider
{
    public static readonly DateTimeOffset StartsAt = new(2026, 10, 24, 3, 0, 0, TimeSpan.Zero);

    private readonly object _gate = new();
    private readonly List<Alarm> _alarms = [];
    private DateTimeOffset _now = StartsAt;
    private long _order;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return _now;
    }

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var alarm = new Alarm(this, callback, state);
        alarm.Change(dueTime, period);
        return alarm;
    }

    /// <summary>The time a number of seconds after the clock started.</summary>
    public DateTimeOffset At(int seconds) => StartsAt.AddSeconds(seconds);

    /// <summary>Seconds since the clock started.</summary>
    public int Seconds
    {
        get
        {
            lock (_gate) return (int)Math.Round((_now - StartsAt).TotalSeconds);
        }
    }

    /// <summary>Timers waiting to fire.</summary>
    public int Waiting
    {
        get
        {
            lock (_gate) return _alarms.Count;
        }
    }

    /// <summary>When the waiting timers fire, in seconds since the clock started, earliest first.</summary>
    public int[] DueTimes
    {
        get
        {
            lock (_gate)
            {
                return [.. _alarms
                    .Where(static alarm => alarm.Due is not null)
                    .Select(static alarm => (int)Math.Ceiling((alarm.Due!.Value - StartsAt).TotalSeconds))
                    .Order()];
            }
        }
    }

    public void AdvanceTo(int seconds) => AdvanceTo(At(seconds));

    /// <summary>Moves the clock forward, firing every timer that falls due on the way, one at a time.</summary>
    public void AdvanceTo(DateTimeOffset target)
    {
        lock (_gate)
        {
            if (target < _now) throw new InvalidOperationException("The test clock can't go backwards.");
        }

        while (true)
        {
            Alarm? next;
            lock (_gate)
            {
                next = _alarms
                    .Where(alarm => alarm.Due is { } due && due <= target)
                    .OrderBy(static alarm => alarm.Due)
                    .ThenBy(static alarm => alarm.Order)
                    .FirstOrDefault();
                if (next is null)
                {
                    _now = target;
                    return;
                }

                _now = next.Due!.Value;
                if (next.Period is { } period)
                {
                    next.Due = _now + period;
                    next.Order = ++_order;
                }
                else
                {
                    next.Due = null;
                    _alarms.Remove(next);
                }
            }

            Fire(next);
        }
    }

    private static void Fire(Alarm alarm)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            var run = new Task(alarm.Fire);
            run.RunSynchronously(TaskScheduler.Default);
            run.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    private bool Change(Alarm alarm, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            if (alarm.Disposed) return false;
            alarm.Order = ++_order;
            if (dueTime == global::System.Threading.Timeout.InfiniteTimeSpan)
            {
                alarm.Due = null;
                alarm.Period = null;
                _alarms.Remove(alarm);
                return true;
            }

            alarm.Due = _now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
            alarm.Period = period <= TimeSpan.Zero || period == global::System.Threading.Timeout.InfiniteTimeSpan ? null : period;
            if (!_alarms.Contains(alarm)) _alarms.Add(alarm);
            return true;
        }
    }

    private void Remove(Alarm alarm)
    {
        lock (_gate)
        {
            alarm.Disposed = true;
            alarm.Due = null;
            _alarms.Remove(alarm);
        }
    }

    private sealed class Alarm(WatchedTime owner, TimerCallback callback, object? state) : ITimer
    {
        public long Order { get; set; }

        public DateTimeOffset? Due { get; set; }

        public TimeSpan? Period { get; set; }

        public bool Disposed { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period) => owner.Change(this, dueTime, period);

        public void Dispose() => owner.Remove(this);

        public ValueTask DisposeAsync()
        {
            owner.Remove(this);
            return ValueTask.CompletedTask;
        }

        public void Fire() => callback(state);
    }
}

/// <summary>Waits for things that happen on other threads, without guessing at sleeps.</summary>
internal static class Checks
{
    public static async Task UntilAsync(Func<bool> condition, string because, int timeoutMs = 10_000, Func<string>? detail = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMs)
            {
                Assert.Fail($"Waited {timeoutMs} ms for {because}." + (detail is null ? "" : " " + detail()));
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    public static async Task StaysAsync(Func<bool> condition, string because, int forMs = 200)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < forMs)
        {
            Assert.True(condition(), because);
            await Task.Delay(10).ConfigureAwait(false);
        }

        Assert.True(condition(), because);
    }
}

/// <summary>Ways an answer can go wrong on the way back.</summary>
internal enum FakeTrouble
{
    None,
    Unreachable,
    Hang,
    Redirect,
    TooBigDeclared,
    TooBigStreamed,
    NotJson,
}

/// <summary>
/// One scripted answer. Status 0 means "answer as Twitch normally would", optionally with other rate-limit headers.
/// </summary>
internal sealed record FakeReply(
    int Status,
    string? Json = null,
    bool Approves = false,
    int? ResetIn = null,
    int? Remaining = null,
    FakeTrouble Trouble = FakeTrouble.None)
{
    public static FakeReply Normal { get; } = new(0);

    /// <summary>She approved the code on Twitch: the token endpoint hands out tokens.</summary>
    public static FakeReply Approved { get; } = new(200, Approves: true);

    public static FakeReply Pending => Message(400, "authorization_pending");

    public static FakeReply SlowDown => Message(400, "slow_down");

    public static FakeReply Denied => Message(400, "access_denied");

    public static FakeReply Declined => Message(400, "authorization_declined");

    public static FakeReply Expired => Message(400, "expired_token");

    public static FakeReply InvalidCode => Message(400, "invalid device code");

    public static FakeReply Secret => Message(400, "missing client secret");

    public static FakeReply Weird => Message(400, "something new");

    public static FakeReply Busy => Message(503, "Service Unavailable");

    public static FakeReply ServerError => Message(500, "Internal Server Error");

    public static FakeReply Unauthorized { get; } = new(401, """{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}""");

    public static FakeReply Garbage { get; } = new(200, Trouble: FakeTrouble.NotJson);

    public static FakeReply Unreachable { get; } = new(0, Trouble: FakeTrouble.Unreachable);

    public static FakeReply Hang { get; } = new(0, Trouble: FakeTrouble.Hang);

    public static FakeReply Redirect { get; } = new(302, Trouble: FakeTrouble.Redirect);

    public static FakeReply TooBigDeclared { get; } = new(200, Trouble: FakeTrouble.TooBigDeclared);

    public static FakeReply TooBigStreamed { get; } = new(200, Trouble: FakeTrouble.TooBigStreamed);

    public static FakeReply Message(int status, string message) => new(status, JsonSerializer.Serialize(new { status, message }));

    public static FakeReply RateLimited(int resetIn) =>
        new(429, """{"error":"Too Many Requests","status":429,"message":"Too Many Requests"}""", ResetIn: resetIn, Remaining: 0);

    /// <summary>A normal answer with these rate-limit headers.</summary>
    public static FakeReply Headers(int remaining, int resetIn) => new(0, ResetIn: resetIn, Remaining: remaining);
}

/// <summary>A sign-in the fake handed out: one access token and one refresh token.</summary>
internal sealed class FakeGrant(string access, string refresh, string clientId, string userId, string login)
{
    public string Access { get; } = access;

    public string Refresh { get; } = refresh;

    public string ClientId { get; } = clientId;

    public string UserId { get; } = userId;

    public string Login { get; set; } = login;

    public bool AccessValid { get; set; } = true;

    public bool RefreshValid { get; set; } = true;

    /// <summary>The permissions she approved for this sign-in.</summary>
    public string[] Scopes { get; set; } = [FakeTwitchApi.Scopes];

    public override string ToString() => $"grant for {Login}";
}

/// <summary>An EventSub subscription the fake accepted.</summary>
internal sealed record FakeSubscription(string Id, string Type, string Version, IReadOnlyDictionary<string, string> Condition, string SessionId, string UserId);

/// <summary>Keeps the answers to one endpoint waiting (the request was already seen) until a test lets them go.</summary>
internal sealed class FakeHold
{
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Released => _released.Task;

    public void Release() => _released.TrySetResult();
}

/// <summary>A request the fake saw.</summary>
internal sealed record SeenRequest(
    string Endpoint,
    string Method,
    string Path,
    string Query,
    IReadOnlyDictionary<string, string>? Form,
    string? Authorization,
    string? ClientIdHeader,
    string? Body,
    int At)
{
    public override string ToString() => $"{Method} {Endpoint} at {At} s";
}

/// <summary>An answer that doesn't say how long it is, so only reading it shows it's too big.</summary>
internal sealed class UnsizedContent(int size) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(new byte[size]).AsTask();

    protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(new byte[size]));

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

/// <summary>
/// A strict stand-in for id.twitch.tv and api.twitch.tv. It checks every request's fields and headers against
/// Twitch's docs and records anything else as a violation, so a wrong field name fails a test here instead of
/// failing when she connects. It never reaches the internet.
/// </summary>
internal sealed class FakeTwitchApi(WatchedTime time) : HttpMessageHandler
{
    public const string ClientId = "fakeclientid0123456789abcd";
    public const string OtherClientId = "otherfakeclient0123456789";
    public const string UserId = "424242";
    public const string Login = "cozyfakestreamer";
    public const string OtherUserId = "777001";
    public const string OtherLogin = "someoneelse_fake";
    public const string UserCode = "QJKT7RMX";
    public const string VerificationUri = "https://www.twitch.tv/activate?public=true&device-code=QJKT7RMX";
    public const string DeviceCodePrefix = "fake-device-code-7f3a9c2e5b";
    public const string AccessPrefix = "fakeaccess";
    public const string RefreshPrefix = "fakerefresh";
    public const string FirstTitle = "Cozy WoW evening";
    public const string Scopes = "channel:manage:broadcast";
    public const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";
    public const int TooBigSize = 70_000;

    private const string FormType = "application/x-www-form-urlencoded";

    private static readonly Dictionary<string, string[]> FormFields = new(StringComparer.Ordinal)
    {
        ["device"] = ["client_id", "scopes"],
        ["token"] = ["client_id", "device_code", "grant_type", "scopes"],
        ["refresh"] = ["client_id", "grant_type", "refresh_token"],
        ["revoke"] = ["client_id", "token"],
    };

    private readonly object _gate = new();
    private readonly List<SeenRequest> _requests = [];
    private readonly List<string> _violations = [];
    private readonly List<string> _titleUpdates = [];
    private readonly List<FakeGrant> _issued = [];
    private readonly Dictionary<string, Queue<FakeReply>> _scripts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeviceCode> _deviceCodes = new(StringComparer.Ordinal);
    private readonly List<FakeSubscription> _subscriptions = [];
    private readonly HashSet<string> _deleted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeHold> _holds = new(StringComparer.Ordinal);
    private string _askedScopes = Scopes;
    private int _grants;
    private int _codes;
    private string _approveUser = UserId;
    private string _approveLogin = Login;
    private bool _unreachable;
    private bool _streamListed;
    private int _viewers = 12;
    private string _title = FirstTitle;
    private int _remaining = 799;
    private int _deviceExpiresIn = 1800;
    private int _deviceInterval = 5;
    private TaskCompletionSource? _refreshHold;

    /// <summary>No internet: every request fails before it reaches Twitch.</summary>
    public bool Unreachable { get { lock (_gate) return _unreachable; } set { lock (_gate) _unreachable = value; } }

    /// <summary>Whether GET /helix/streams lists her stream (Twitch can take a minute to list a new one).</summary>
    public bool StreamListed { get { lock (_gate) return _streamListed; } set { lock (_gate) _streamListed = value; } }

    public int Viewers { get { lock (_gate) return _viewers; } set { lock (_gate) _viewers = value; } }

    /// <summary>Her title on the fake Twitch.</summary>
    public string Title { get { lock (_gate) return _title; } set { lock (_gate) _title = value; } }

    /// <summary>Ratelimit-Remaining on normal Helix answers.</summary>
    public int Remaining { get { lock (_gate) return _remaining; } set { lock (_gate) _remaining = value; } }

    public int DeviceExpiresIn { get { lock (_gate) return _deviceExpiresIn; } set { lock (_gate) _deviceExpiresIn = value; } }

    public int DeviceInterval { get { lock (_gate) return _deviceInterval; } set { lock (_gate) _deviceInterval = value; } }

    /// <summary>While set, a good refresh waits for this before it answers (create it with RunContinuationsAsynchronously).</summary>
    public TaskCompletionSource? RefreshHold { get { lock (_gate) return _refreshHold; } set { lock (_gate) _refreshHold = value; } }

    /// <summary>The permissions a sign-in must ask for (exactly, space-separated); an approved code grants them.</summary>
    public string AskedScopes { get { lock (_gate) return _askedScopes; } set { lock (_gate) _askedScopes = value; } }

    /// <summary>Every EventSub subscription accepted, in order (including the ones taken back since).</summary>
    public IReadOnlyList<FakeSubscription> Subscriptions
    {
        get
        {
            lock (_gate) return [.. _subscriptions];
        }
    }

    /// <summary>The EventSub subscriptions accepted and not taken back, in order: what Twitch would still send.</summary>
    public IReadOnlyList<FakeSubscription> ActiveSubscriptions
    {
        get
        {
            lock (_gate) return [.. _subscriptions.Where(subscription => !_deleted.Contains(subscription.Id))];
        }
    }

    public IReadOnlyList<SeenRequest> Requests
    {
        get
        {
            lock (_gate) return [.. _requests];
        }
    }

    public IReadOnlyList<string> Violations
    {
        get
        {
            lock (_gate) return [.. _violations];
        }
    }

    /// <summary>Every title a PATCH set, in order.</summary>
    public IReadOnlyList<string> TitleUpdates
    {
        get
        {
            lock (_gate) return [.. _titleUpdates];
        }
    }

    /// <summary>Every sign-in handed out, in order.</summary>
    public IReadOnlyList<FakeGrant> Issued
    {
        get
        {
            lock (_gate) return [.. _issued];
        }
    }

    public int Count(string endpoint)
    {
        lock (_gate) return _requests.Count(request => request.Endpoint == endpoint);
    }

    /// <summary>When an endpoint was asked, in seconds on the test clock.</summary>
    public int[] Times(string endpoint)
    {
        lock (_gate) return [.. _requests.Where(request => request.Endpoint == endpoint).Select(static request => request.At)];
    }

    /// <summary>Queues answers for an endpoint. They're used in order, only by requests that pass the checks.</summary>
    public void Script(string endpoint, params FakeReply[] replies)
    {
        lock (_gate)
        {
            if (!_scripts.TryGetValue(endpoint, out var queue)) _scripts[endpoint] = queue = new Queue<FakeReply>();
            foreach (var reply in replies) queue.Enqueue(reply);
        }
    }

    /// <summary>Makes the answers to an endpoint wait, once the request has been seen and checked, until the hold is released.</summary>
    public FakeHold Hold(string endpoint)
    {
        var hold = new FakeHold();
        lock (_gate) _holds[endpoint] = hold;
        return hold;
    }

    /// <summary>Hands out a sign-in, as if she had connected before.</summary>
    public FakeGrant Grant(string clientId = ClientId, string userId = UserId, string login = Login, string[]? scopes = null)
    {
        lock (_gate)
        {
            var grant = GrantLocked(clientId, userId, login);
            if (scopes is not null) grant.Scopes = scopes;
            return grant;
        }
    }

    /// <summary>Whose account the next approved code signs in.</summary>
    public void ApproveAs(string userId, string login)
    {
        lock (_gate)
        {
            _approveUser = userId;
            _approveLogin = login;
        }
    }

    /// <summary>She changed her Twitch name.</summary>
    public void Rename(string login)
    {
        lock (_gate)
        {
            _approveLogin = login;
            foreach (var grant in _issued) grant.Login = login;
        }
    }

    /// <summary>Every access token runs out (they last about 4 hours); refresh tokens still work.</summary>
    public void ExpireAccessTokens()
    {
        lock (_gate)
        {
            foreach (var grant in _issued) grant.AccessValid = false;
        }
    }

    /// <summary>She took the app's access back on Twitch (or changed her password): nothing works any more.</summary>
    public void RevokeEverything()
    {
        lock (_gate)
        {
            foreach (var grant in _issued)
            {
                grant.AccessValid = false;
                grant.RefreshValid = false;
            }
        }
    }

    private FakeGrant GrantLocked(string clientId, string userId, string login)
    {
        var tail = (++_grants).ToString("D4", CultureInfo.InvariantCulture) + string.Concat(Enumerable.Repeat("ab12", 4));
        var grant = new FakeGrant(AccessPrefix + tail, RefreshPrefix + tail, clientId, userId, login);
        _issued.Add(grant);
        return grant;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("fake: a request with no address");
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var mediaType = request.Content?.Headers.ContentType?.MediaType;
        var problems = new List<string>();
        var form = mediaType == FormType ? ParseForm(body ?? "", problems) : null;
        var endpoint = Route(uri, request.Method, form);
        var at = time.Seconds;
        lock (_gate)
        {
            _requests.Add(new SeenRequest(
                endpoint, request.Method.Method, uri.AbsolutePath, uri.Query, form,
                request.Headers.Authorization?.ToString(), Header(request, "Client-Id"), body, at));
            if (_unreachable) throw new HttpRequestException("fake: Twitch can't be reached");
        }

        HttpResponseMessage? refused;
        FakeGrant? grant = null;
        string? title = null;
        lock (_gate)
        {
            refused = endpoint switch
            {
                "device" or "token" or "refresh" or "revoke" => CheckForm(endpoint, request, uri, mediaType, form, problems),
                "validate" => CheckValidate(request, uri, problems),
                "streams" or "channels" or "update" => CheckHelix(endpoint, request, uri, mediaType, body, problems, out grant, out title),
                "eventsub" => CheckEventSub(request, uri, mediaType, body, problems, out grant),
                "unsubscribe" => CheckUnsubscribe(request, uri, problems, out grant),
                _ => Refuse(problems, 404, $"there's no {request.Method.Method} {uri.GetLeftPart(UriPartial.Path)} in Twitch's docs"),
            };

            if (refused is null && endpoint == "token"
                && (!_deviceCodes.TryGetValue(form!["device_code"], out var code) || code.Used || code.ClientId != form["client_id"]))
            {
                refused = Json(400, Said(400, "invalid device code"));
            }
        }

        if (refused is not null) return refused;

        FakeReply reply;
        FakeHold? hold;
        lock (_gate)
        {
            reply = _scripts.TryGetValue(endpoint, out var queue) && queue.Count > 0 ? queue.Dequeue() : FakeReply.Normal;
            _holds.TryGetValue(endpoint, out hold);
        }

        if (hold is not null) await hold.Released.WaitAsync(cancellationToken).ConfigureAwait(false);

        switch (reply.Trouble)
        {
            case FakeTrouble.Unreachable:
                throw new HttpRequestException("fake: Twitch can't be reached");
            case FakeTrouble.Hang:
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                throw new OperationCanceledException(cancellationToken);
            case FakeTrouble.Redirect:
                {
                    var moved = new HttpResponseMessage(HttpStatusCode.Found);
                    moved.Headers.Location = new Uri("https://elsewhere.example" + uri.AbsolutePath);
                    return moved;
                }

            case FakeTrouble.TooBigDeclared:
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[TooBigSize]) };
            case FakeTrouble.TooBigStreamed:
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnsizedContent(TooBigSize) };
            case FakeTrouble.NotJson:
                return new HttpResponseMessage((HttpStatusCode)reply.Status)
                {
                    Content = new StringContent("<html><body>Something went wrong.</body></html>", Encoding.UTF8, "text/html"),
                };
        }

        if (reply.Status != 0 && !reply.Approves)
        {
            var scripted = Json(reply.Status, reply.Json ?? "");
            return reply.ResetIn is not null || reply.Remaining is not null ? WithRateLimit(scripted, reply) : scripted;
        }

        if (endpoint == "refresh") return await RefreshAsync(form!, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            return endpoint switch
            {
                "device" => DeviceLocked(form!),
                "token" => TokenLocked(form!, reply),
                "validate" => ValidateLocked(request.Headers.Authorization!.Parameter!),
                "revoke" => RevokeLocked(form!),
                "streams" => WithRateLimit(StreamsLocked(grant!), reply),
                "channels" => WithRateLimit(ChannelsLocked(grant!), reply),
                "eventsub" => WithRateLimit(SubscribeLocked(grant!, body!), reply),
                "unsubscribe" => WithRateLimit(UnsubscribeLocked(grant!, Uri.UnescapeDataString(uri.Query["?id=".Length..])), reply),
                _ => WithRateLimit(UpdateLocked(title!), reply),
            };
        }
    }

    /// <summary>Under the lock: records what's wrong and answers the way Twitch answers a malformed request.</summary>
    private HttpResponseMessage? Refuse(List<string> problems, int status = 400, string? problem = null)
    {
        if (problem is not null) problems.Add(problem);
        if (problems.Count == 0) return null;
        _violations.AddRange(problems);
        return Json(status, Said(status, "fake: " + string.Join("; ", problems)));
    }

    private HttpResponseMessage? CheckForm(
        string endpoint, HttpRequestMessage request, Uri uri, string? mediaType, Dictionary<string, string>? form, List<string> problems)
    {
        if (mediaType != FormType) problems.Add($"{endpoint}: Twitch's docs send these fields as a form ({FormType}), not {mediaType ?? "nothing"}");
        if (uri.Query.Length > 0) problems.Add($"{endpoint}: the fields go in the body, not the address");
        if (request.Headers.Authorization is not null) problems.Add($"{endpoint}: no Authorization header is sent here");
        if (request.Headers.Contains("Client-Id")) problems.Add($"{endpoint}: no Client-Id header is sent here");
        if (form is not null)
        {
            var expected = FormFields[endpoint];
            var sent = form.Keys.Order(StringComparer.Ordinal).ToArray();
            if (!sent.SequenceEqual(expected, StringComparer.Ordinal))
            {
                problems.Add($"{endpoint}: the docs' fields are {string.Join(", ", expected)}, but it sent {string.Join(", ", sent)}");
            }

            foreach (var (name, value) in form)
            {
                if (value.Length == 0) problems.Add($"{endpoint}: {name} is empty");
            }

            if ((endpoint is "device" or "token") && form.TryGetValue("scopes", out var scopes) && scopes != _askedScopes)
            {
                problems.Add($"{endpoint}: scopes must be exactly {_askedScopes}");
            }

            if (endpoint == "token" && form.TryGetValue("grant_type", out var grantType) && grantType != DeviceGrant)
            {
                problems.Add($"token: grant_type must be {DeviceGrant}");
            }
        }

        return Refuse(problems);
    }

    private HttpResponseMessage? CheckValidate(HttpRequestMessage request, Uri uri, List<string> problems)
    {
        if (request.Headers.Authorization is not { Scheme: "OAuth", Parameter.Length: > 0 })
        {
            problems.Add("validate: the docs send \"Authorization: OAuth <access token>\"");
        }

        if (request.Headers.Contains("Client-Id")) problems.Add("validate: no Client-Id header is sent here");
        if (uri.Query.Length > 0) problems.Add("validate: nothing goes in the address");
        if (request.Content is not null) problems.Add("validate: it has no body");
        return Refuse(problems, 401);
    }

    private HttpResponseMessage? CheckHelix(
        string endpoint,
        HttpRequestMessage request,
        Uri uri,
        string? mediaType,
        string? body,
        List<string> problems,
        out FakeGrant? grant,
        out string? title)
    {
        grant = null;
        title = null;
        var authorization = request.Headers.Authorization;
        if (authorization is not { Scheme: "Bearer", Parameter.Length: > 0 })
        {
            problems.Add($"{endpoint}: Helix needs \"Authorization: Bearer <access token>\"");
        }

        var clientIds = request.Headers.TryGetValues("Client-Id", out var values) ? values.ToArray() : Array.Empty<string>();
        if (clientIds.Length != 1) problems.Add($"{endpoint}: Helix needs exactly one Client-Id header");
        if (problems.Count > 0) return Refuse(problems, 401);

        var token = authorization!.Parameter;
        var found = _issued.FirstOrDefault(issued => issued.Access == token);
        if (found is not { AccessValid: true })
        {
            return Json(401, """{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}""");
        }

        if (found.ClientId != clientIds[0])
        {
            return Refuse(problems, 401, $"{endpoint}: the Client-Id header isn't the Client ID the token was made for");
        }

        var expectedQuery = (endpoint == "streams" ? "?user_id=" : "?broadcaster_id=") + found.UserId;
        if (uri.Query != expectedQuery) problems.Add($"{endpoint}: the address should end with {expectedQuery}");
        if (endpoint == "update")
        {
            if (mediaType != "application/json") problems.Add("update: the docs send JSON");
            title = ReadTitle(body, problems);
        }
        else if (request.Content is not null)
        {
            problems.Add($"{endpoint}: a GET has no body");
        }

        grant = found;
        return Refuse(problems);
    }

    private static string? ReadTitle(string? body, List<string> problems)
    {
        try
        {
            using var document = JsonDocument.Parse(body ?? "");
            var fields = document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToArray()
                : Array.Empty<JsonProperty>();
            if (fields is [{ Name: "title", Value.ValueKind: JsonValueKind.String } only]) return only.Value.GetString();
            problems.Add("update: only {\"title\": ...} should be sent, so nothing else changes");
        }
        catch (JsonException)
        {
            problems.Add("update: the body isn't JSON");
        }

        return null;
    }

    private HttpResponseMessage DeviceLocked(Dictionary<string, string> form)
    {
        var clientId = form["client_id"];
        if (clientId is not (ClientId or OtherClientId)) return Json(400, Said(400, "invalid client"));
        var code = DeviceCodePrefix + (++_codes).ToString(CultureInfo.InvariantCulture);
        _deviceCodes[code] = new DeviceCode(clientId);
        return Json(200, JsonSerializer.Serialize(new
        {
            device_code = code,
            expires_in = _deviceExpiresIn,
            interval = _deviceInterval,
            user_code = UserCode,
            verification_uri = VerificationUri,
        }));
    }

    private HttpResponseMessage TokenLocked(Dictionary<string, string> form, FakeReply reply)
    {
        if (!reply.Approves) return Json(400, Said(400, "authorization_pending"));
        _deviceCodes[form["device_code"]].Used = true;
        var grant = GrantLocked(form["client_id"], _approveUser, _approveLogin);
        grant.Scopes = form["scopes"].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Json(200, Tokens(grant));
    }

    /// <summary>A public client's refresh token works once: the old sign-in stops working and a new one is handed out.</summary>
    private async Task<HttpResponseMessage> RefreshAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        HttpResponseMessage answer;
        TaskCompletionSource? hold;
        lock (_gate)
        {
            var old = _issued.FirstOrDefault(issued => issued.Refresh == form["refresh_token"]);
            if (old is not { RefreshValid: true } || old.ClientId != form["client_id"])
            {
                return Json(400, """{"error":"Bad Request","status":400,"message":"Invalid refresh token"}""");
            }

            old.AccessValid = false;
            old.RefreshValid = false;
            var renewed = GrantLocked(old.ClientId, old.UserId, old.Login);
            renewed.Scopes = old.Scopes;
            answer = Json(200, Tokens(renewed));
            hold = _refreshHold;
        }

        if (hold is not null) await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return answer;
    }

    private HttpResponseMessage ValidateLocked(string token)
    {
        var grant = _issued.FirstOrDefault(issued => issued.Access == token);
        if (grant is not { AccessValid: true }) return Json(401, Said(401, "invalid access token"));
        return Json(200, JsonSerializer.Serialize(new
        {
            client_id = grant.ClientId,
            login = grant.Login,
            scopes = grant.Scopes,
            user_id = grant.UserId,
            expires_in = 14_400,
        }));
    }

    private HttpResponseMessage RevokeLocked(Dictionary<string, string> form)
    {
        var clientId = form["client_id"];
        if (clientId is not (ClientId or OtherClientId)) return Json(404, Said(404, "client does not exist"));
        var grant = _issued.FirstOrDefault(issued => issued.Access == form["token"]);
        if (grant is not { AccessValid: true }) return Json(400, Said(400, "Invalid token"));
        if (grant.ClientId != clientId) return Json(403, Said(403, "the token wasn't made for this client"));
        grant.AccessValid = false;
        grant.RefreshValid = false;
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    private HttpResponseMessage StreamsLocked(FakeGrant grant)
    {
        var data = new List<object>();
        if (_streamListed)
        {
            data.Add(new
            {
                id = "40001234567",
                user_id = grant.UserId,
                user_login = grant.Login,
                user_name = grant.Login,
                game_id = "18122",
                game_name = "World of Warcraft",
                type = "live",
                title = _title,
                viewer_count = _viewers,
                started_at = "2026-10-24T03:00:00Z",
                language = "en",
                tags = new[] { "Cozy" },
                is_mature = false,
            });
        }

        return Json(200, JsonSerializer.Serialize(new { data, pagination = new { } }));
    }

    private HttpResponseMessage ChannelsLocked(FakeGrant grant) => Json(200, JsonSerializer.Serialize(new
    {
        data = new[]
        {
            new
            {
                broadcaster_id = grant.UserId,
                broadcaster_login = grant.Login,
                broadcaster_name = grant.Login,
                broadcaster_language = "en",
                game_id = "18122",
                game_name = "World of Warcraft",
                title = _title,
                delay = 0,
                tags = new[] { "Cozy" },
                content_classification_labels = Array.Empty<string>(),
                is_branded_content = false,
            },
        },
    }));

    private HttpResponseMessage UpdateLocked(string title)
    {
        if (title.Length is 0 or > 140)
        {
            _violations.Add($"update: Stream Studio should never send a title of {title.Length} characters");
            return Json(400, Said(400, "The title is invalid."));
        }

        _title = title;
        _titleUpdates.Add(title);
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    /// <summary>Helix's rate-limit headers: 800 points a minute, with what's left and when it fills up again.</summary>
    private HttpResponseMessage WithRateLimit(HttpResponseMessage response, FakeReply reply)
    {
        var reset = time.GetUtcNow().AddSeconds(reply.ResetIn ?? 60).ToUnixTimeSeconds();
        response.Headers.TryAddWithoutValidation("Ratelimit-Limit", "800");
        response.Headers.TryAddWithoutValidation("Ratelimit-Remaining", (reply.Remaining ?? Remaining).ToString(CultureInfo.InvariantCulture));
        response.Headers.TryAddWithoutValidation("Ratelimit-Reset", reset.ToString(CultureInfo.InvariantCulture));
        return response;
    }

    private static string Tokens(FakeGrant grant) => JsonSerializer.Serialize(new
    {
        access_token = grant.Access,
        expires_in = 14_400,
        refresh_token = grant.Refresh,
        scope = grant.Scopes,
        token_type = "bearer",
    });

    /// <summary>The permission Twitch's docs say each event type needs (null: none).</summary>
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

    private HttpResponseMessage? CheckEventSub(HttpRequestMessage request, Uri uri, string? mediaType, string? body, List<string> problems, out FakeGrant? grant)
    {
        grant = null;
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter.Length: > 0 } authorization)
        {
            problems.Add("eventsub: Helix needs \"Authorization: Bearer <user access token>\"");
            return Refuse(problems, 401);
        }

        var clientIds = request.Headers.TryGetValues("Client-Id", out var values) ? values.ToArray() : Array.Empty<string>();
        if (clientIds.Length != 1) problems.Add("eventsub: Helix needs exactly one Client-Id header");
        if (uri.Query.Length > 0) problems.Add("eventsub: nothing goes in the address");
        if (mediaType != "application/json") problems.Add("eventsub: the docs send JSON");
        if (problems.Count > 0) return Refuse(problems, 400);

        var found = _issued.FirstOrDefault(issued => issued.Access == authorization.Parameter);
        if (found is not { AccessValid: true }) return Json(401, """{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}""");
        if (found.ClientId != clientIds[0]) return Refuse(problems, 401, "eventsub: the Client-Id header isn't the Client ID the token was made for");

        try
        {
            using var document = JsonDocument.Parse(body ?? "");
            var root = document.RootElement;
            var type = root.GetProperty("type").GetString() ?? "";
            var version = root.GetProperty("version").GetString() ?? "";
            var transport = root.GetProperty("transport");
            if (transport.GetProperty("method").GetString() != "websocket") problems.Add("eventsub: the transport must be websocket");
            if (string.IsNullOrEmpty(transport.GetProperty("session_id").GetString())) problems.Add("eventsub: the session_id is missing");
            if (!EventTypes.TryGetValue(type, out var known))
            {
                problems.Add($"eventsub: {type} isn't a type Stream Studio should ask for");
            }
            else
            {
                if (version != known.Version) problems.Add($"eventsub: {type} is version {known.Version}, not {version}");
                var condition = root.GetProperty("condition").EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value.GetString() ?? "", StringComparer.Ordinal);
                if (!condition.Keys.Order(StringComparer.Ordinal).SequenceEqual(known.Condition.Order(StringComparer.Ordinal)))
                {
                    problems.Add($"eventsub: {type}'s condition is {string.Join(", ", known.Condition)}, but it sent {string.Join(", ", condition.Keys)}");
                }

                if (condition.Values.Any(value => value != found.UserId)) problems.Add($"eventsub: {type}'s condition must be her own channel");
                if (problems.Count == 0 && known.Scope is { } scope && !found.Scopes.Contains(scope))
                {
                    return Json(403, """{"error":"Forbidden","status":403,"message":"subscription missing proper authorization"}""");
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            problems.Add("eventsub: the body isn't the JSON Twitch's docs describe");
        }

        grant = found;
        return Refuse(problems);
    }

    private HttpResponseMessage? CheckUnsubscribe(HttpRequestMessage request, Uri uri, List<string> problems, out FakeGrant? grant)
    {
        grant = null;
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter.Length: > 0 } authorization)
        {
            problems.Add("unsubscribe: Helix needs \"Authorization: Bearer <access token>\"");
            return Refuse(problems, 401);
        }

        var clientIds = request.Headers.TryGetValues("Client-Id", out var values) ? values.ToArray() : Array.Empty<string>();
        if (clientIds.Length != 1) problems.Add("unsubscribe: Helix needs exactly one Client-Id header");
        if (!uri.Query.StartsWith("?id=", StringComparison.Ordinal) || uri.Query.Length == "?id=".Length || uri.Query.Contains('&'))
        {
            problems.Add("unsubscribe: the address should end with ?id= and the subscription's id, and nothing else");
        }

        if (request.Content is not null) problems.Add("unsubscribe: a DELETE has no body");
        if (problems.Count > 0) return Refuse(problems, 400);

        var found = _issued.FirstOrDefault(issued => issued.Access == authorization.Parameter);
        if (found is not { AccessValid: true }) return Json(401, """{"error":"Unauthorized","status":401,"message":"Invalid OAuth token"}""");
        if (found.ClientId != clientIds[0]) return Refuse(problems, 401, "unsubscribe: the Client-Id header isn't the Client ID the token was made for");

        grant = found;
        return null;
    }

    private HttpResponseMessage SubscribeLocked(FakeGrant grant, string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var type = root.GetProperty("type").GetString()!;
        var version = root.GetProperty("version").GetString()!;
        var condition = root.GetProperty("condition").EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value.GetString() ?? "", StringComparer.Ordinal);
        var sessionId = root.GetProperty("transport").GetProperty("session_id").GetString()!;
        if (_subscriptions.Any(s => s.Type == type && s.SessionId == sessionId && !_deleted.Contains(s.Id)))
        {
            return Json(409, """{"error":"Conflict","status":409,"message":"subscription already exists"}""");
        }

        var id = "fake-subscription-" + (_subscriptions.Count + 1).ToString(CultureInfo.InvariantCulture);
        _subscriptions.Add(new FakeSubscription(id, type, version, condition, sessionId, grant.UserId));
        return Json(202, JsonSerializer.Serialize(new
        {
            data = new[]
            {
                new
                {
                    id,
                    status = "enabled",
                    type,
                    version,
                    condition,
                    created_at = "2026-11-01T17:00:00Z",
                    transport = new { method = "websocket", session_id = sessionId, connected_at = "2026-11-01T17:00:00Z" },
                    cost = 0,
                },
            },
            total = _subscriptions.Count(s => !_deleted.Contains(s.Id)),
            total_cost = 0,
            max_total_cost = 10,
        }));
    }

    /// <summary>Twitch takes her own subscription back (204), or says it isn't there (404).</summary>
    private HttpResponseMessage UnsubscribeLocked(FakeGrant grant, string id)
    {
        var found = _subscriptions.FirstOrDefault(s => s.Id == id && s.UserId == grant.UserId && !_deleted.Contains(s.Id));
        if (found is null) return Json(404, Said(404, "The subscription was not found."));
        _deleted.Add(id);
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private static HttpResponseMessage Json(int status, string json) =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Said(int status, string message) => JsonSerializer.Serialize(new { status, message });

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;

    private static Dictionary<string, string> ParseForm(string body, List<string> problems)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var cut = pair.IndexOf('=');
            var name = Decode(cut < 0 ? pair : pair[..cut]);
            var value = cut < 0 ? "" : Decode(pair[(cut + 1)..]);
            if (!form.TryAdd(name, value)) problems.Add($"the form sends {name} twice");
        }

        return form;
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

    private static string Route(Uri uri, HttpMethod method, Dictionary<string, string>? form)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return "unknown";
        return (uri.Host, method.Method, uri.AbsolutePath) switch
        {
            ("id.twitch.tv", "POST", "/oauth2/device") => "device",
            ("id.twitch.tv", "POST", "/oauth2/token") =>
                form is not null && form.TryGetValue("grant_type", out var grantType) && grantType == "refresh_token" ? "refresh" : "token",
            ("id.twitch.tv", "GET", "/oauth2/validate") => "validate",
            ("id.twitch.tv", "POST", "/oauth2/revoke") => "revoke",
            ("api.twitch.tv", "GET", "/helix/streams") => "streams",
            ("api.twitch.tv", "GET", "/helix/channels") => "channels",
            ("api.twitch.tv", "PATCH", "/helix/channels") => "update",
            ("api.twitch.tv", "POST", "/helix/eventsub/subscriptions") => "eventsub",
            ("api.twitch.tv", "DELETE", "/helix/eventsub/subscriptions") => "unsubscribe",
            _ => "unknown",
        };
    }

    private sealed class DeviceCode(string clientId)
    {
        public string ClientId { get; } = clientId;

        public bool Used { get; set; }
    }
}

/// <summary>Every log line the code under test wrote, so tests can check that no token ever reaches a log.</summary>
internal sealed class SharedLog
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyList<string> Lines => [.. _lines];

    public string Text => string.Join(Environment.NewLine, _lines);

    public void Add(string line) => _lines.Enqueue(line);

    public bool Has(string text) => _lines.Any(line => line.Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A logger that writes each message and every value passed with it into a <see cref="SharedLog"/>.</summary>
internal sealed class Recorder<T>(SharedLog log) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var line = new StringBuilder().Append(logLevel).Append(": ").Append(formatter(state, exception));
        if (state is IEnumerable<KeyValuePair<string, object?>> values)
        {
            foreach (var (name, value) in values)
            {
                if (name != "{OriginalFormat}") line.Append(" | ").Append(name).Append('=').Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }

        if (exception is not null) line.Append(" | ").Append(exception);
        log.Add(line.ToString());
    }
}

/// <summary>Layer 10's live test, played by hand: live, the minute's grace after a stop, a key test, or off.</summary>
internal sealed class FakeSoundKeys : ISoundKeys
{
    private SoundKeysState _state = SoundKeysState.Off;

    public SoundKeysState State => Volatile.Read(ref _state);

    public event EventHandler? Changed;

    public void Set(SoundKeysState state)
    {
        Volatile.Write(ref _state, state);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void GoLive() => Set(new SoundKeysState(true, null, null));

    public void StopWithGrace(DateTimeOffset endsAt) => Set(new SoundKeysState(false, endsAt, null));

    public void Off() => Set(SoundKeysState.Off);

    public void Testing(DateTimeOffset endsAt) => Set(new SoundKeysState(false, null, endsAt));

    public void StartTest() => throw new NotSupportedException("The Twitch code never starts a key test.");

    public void StopTest() => throw new NotSupportedException("The Twitch code never stops a key test.");
}

/// <summary>Settings kept in memory, changed the way the real service changes them (a copy, then Changed).</summary>
internal sealed class TwitchTestSettings(AppSettings? initial = null) : ISettingsService
{
    private readonly object _gate = new();
    private AppSettings _current = initial ?? new AppSettings();
    private int _updates;

    public AppSettings Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    public string? LoadWarning => null;

    public int Updates => Volatile.Read(ref _updates);

    /// <summary>Runs on the changing thread after each change is kept, before Changed is raised.</summary>
    public Action<AppSettings>? OnUpdate { get; set; }

    public event EventHandler? Changed;

    public AppSettings Update(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        AppSettings next;
        lock (_gate)
        {
            next = StudioJson.DeepClone(_current);
            mutate(next);
            _current = next;
        }

        Interlocked.Increment(ref _updates);
        OnUpdate?.Invoke(next);
        Changed?.Invoke(this, EventArgs.Empty);
        return next;
    }

    public void TurnOnTwitch(bool on) =>
        Update(settings => settings.Destinations.First(destination => destination.Id == DestinationSettings.TwitchId).Enabled = on);
}

/// <summary>The secrets store, in memory.</summary>
internal sealed class LockedSecrets : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? LoadWarning => null;

    public int Count => _values.Count;

    public IReadOnlyList<string> Names => [.. _values.Keys.Order(StringComparer.Ordinal)];

    public event EventHandler<string>? Changed;

    public string? Get(string name) => _values.TryGetValue(name, out var value) ? value : null;

    public bool Has(string name) => _values.ContainsKey(name);

    public void Set(string name, string? value)
    {
        if (string.IsNullOrEmpty(value)) _values.TryRemove(name, out _);
        else _values[name] = value;
        Changed?.Invoke(this, name);
    }
}

/// <summary>
/// Her Twitch account and channel wired the way the app wires them, but to the strict fake Twitch API, the test clock,
/// settings and secrets in memory, and layer 10's live test played by hand. Every log line is kept and checked for secrets.
/// </summary>
internal sealed class TwitchRig : IDisposable
{
    private readonly ConcurrentQueue<TwitchAccountStatus> _accountSeen = new();
    private readonly ConcurrentQueue<ChannelStatus> _channelSeen = new();
    private readonly string? _builtInClientId;

    /// <param name="connected">She connected before: her sign-in is saved, and checked with Twitch when the rig starts.</param>
    /// <param name="clientIdSaved">Her app's Client ID is saved, but she isn't connected.</param>
    /// <param name="twitchOn">Twitch is turned on in her destinations.</param>
    /// <param name="options">Where the API is and its limits (Twitch's real addresses by default; the fake answers for them).</param>
    /// <param name="leftoverTokens">Tokens are in secrets.dat with no sign-in in her settings to go with them.</param>
    /// <param name="savedUserId">The user ID saved with her sign-in, when it isn't the one Twitch says the token is for.</param>
    /// <param name="savedScopes">The permissions she approved with the saved sign-in (the stream title's when null).</param>
    /// <param name="needs">The permissions her alerts need, asked for on top of the stream title's.</param>
    /// <param name="builtInClientId">Stream Studio's own Client ID, used when she hasn't saved one (none by default, like a fork that hasn't set one).</param>
    public TwitchRig(
        bool connected = false,
        bool clientIdSaved = false,
        bool twitchOn = true,
        TwitchApiOptions? options = null,
        bool leftoverTokens = false,
        string? savedUserId = null,
        string[]? savedScopes = null,
        ITwitchScopeNeeds? needs = null,
        string? builtInClientId = null)
    {
        _builtInClientId = builtInClientId;
        Fake = new FakeTwitchApi(Time);
        var initial = new AppSettings();
        initial.Destinations.First(static destination => destination.Id == DestinationSettings.TwitchId).Enabled = twitchOn;
        if (connected || clientIdSaved) initial.Twitch.ClientId = FakeTwitchApi.ClientId;
        if (connected)
        {
            Saved = Fake.Grant(scopes: savedScopes);
            initial.Twitch.UserId = savedUserId ?? FakeTwitchApi.UserId;
            initial.Twitch.Login = FakeTwitchApi.Login;
        }

        if (connected || leftoverTokens)
        {
            var tokens = Saved ?? Fake.Grant();
            Secrets.Set(TwitchSecretNames.AccessToken, tokens.Access);
            Secrets.Set(TwitchSecretNames.RefreshToken, tokens.Refresh);
        }

        Settings = new TwitchTestSettings(initial);
        Options = options ?? new TwitchApiOptions();
        Api = new TwitchApi(Options, new Recorder<TwitchApi>(Log), Fake);
        Account = new TwitchAccount(Api, Settings, Secrets, Masker, Time, new Recorder<TwitchAccount>(Log), needs, builtInClientId);
        Channel = new TwitchChannel(Account, Api, Keys, Settings, Masker, Time, new Recorder<TwitchChannel>(Log));
        Account.Changed += (_, _) => _accountSeen.Enqueue(Account.Status);
        Channel.Changed += (_, _) => _channelSeen.Enqueue(Channel.Status);
    }

    public WatchedTime Time { get; } = new();

    public FakeTwitchApi Fake { get; }

    public SharedLog Log { get; } = new();

    public TwitchTestSettings Settings { get; }

    public LockedSecrets Secrets { get; } = new();

    public FakeSoundKeys Keys { get; } = new();

    public SecretMasker Masker { get; } = new();

    public TwitchApiOptions Options { get; }

    public TwitchApi Api { get; }

    public TwitchAccount Account { get; }

    public TwitchChannel Channel { get; }

    /// <summary>The sign-in that was saved before the rig started, when it was made connected.</summary>
    public FakeGrant? Saved { get; }

    /// <summary>The account's status each time it said it changed, in order.</summary>
    public IReadOnlyList<TwitchAccountStatus> AccountSeen => [.. _accountSeen];

    /// <summary>The channel's status each time it said it changed, in order.</summary>
    public IReadOnlyList<ChannelStatus> ChannelSeen => [.. _channelSeen];

    /// <summary>Stream Studio started.</summary>
    public void Start()
    {
        Account.Start();
        Channel.Start();
    }

    /// <summary>Waits until exactly these timers wait on the clock (seconds since it started), so moving it fires them.</summary>
    public Task ExpectDueAsync(params int[] due) =>
        UntilAsync(() => Time.DueTimes.SequenceEqual(due.Order()), $"timers due at [{string.Join(", ", due)}]");

    /// <summary>Waits until an endpoint has been asked exactly at these times (seconds on the test clock).</summary>
    public Task ExpectTimesAsync(string endpoint, params int[] times) =>
        UntilAsync(() => Fake.Times(endpoint).SequenceEqual(times), $"{endpoint} asked at [{string.Join(", ", times)}]");

    public Task UntilAsync(Func<bool> condition, string because) => Checks.UntilAsync(condition, because, detail: Describe);

    /// <summary>Where everything is, for a failed test's message. Never has a token in it.</summary>
    public string Describe() =>
        $"Clock at {Time.Seconds} s; timers due at [{string.Join(", ", Time.DueTimes)}]; account {Account.Status}; channel {Channel.Status}; "
        + $"requests [{string.Join("; ", Fake.Requests)}]; violations [{string.Join("; ", Fake.Violations)}].";

    /// <summary>
    /// Twitch's docs were followed, and no token, device code or Client ID reached the log or a status (the Client ID may be
    /// in her settings; the tokens and the device code may not).
    /// </summary>
    public void AssertClean(params string[] alsoSecret)
    {
        Assert.True(Fake.Violations.Count == 0, "The fake Twitch API saw requests Twitch's docs don't allow: " + string.Join("; ", Fake.Violations));
        string[] tokens = [FakeTwitchApi.AccessPrefix, FakeTwitchApi.RefreshPrefix, FakeTwitchApi.DeviceCodePrefix, .. alsoSecret];
        string[] ids = string.IsNullOrWhiteSpace(_builtInClientId)
            ? [FakeTwitchApi.ClientId, FakeTwitchApi.OtherClientId]
            : [FakeTwitchApi.ClientId, FakeTwitchApi.OtherClientId, _builtInClientId];
        var statuses = string.Join(Environment.NewLine, AccountSeen.Append(Account.Status)) + Environment.NewLine
            + string.Join(Environment.NewLine, ChannelSeen.Append(Channel.Status));
        var settings = JsonSerializer.Serialize(Settings.Current, StudioJson.File);
        foreach (var secret in tokens.Concat(ids))
        {
            Assert.False(Log.Text.Contains(secret, StringComparison.OrdinalIgnoreCase), "A Twitch secret or the Client ID is in the log.");
            Assert.False(statuses.Contains(secret, StringComparison.OrdinalIgnoreCase), "A Twitch secret or the Client ID is in a status.");
        }

        foreach (var secret in tokens)
        {
            Assert.False(settings.Contains(secret, StringComparison.OrdinalIgnoreCase), "A Twitch token or the device code is in her settings.");
        }
    }

    public void Dispose()
    {
        Channel.Dispose();
        Account.Dispose();
        Api.Dispose();
    }
}
