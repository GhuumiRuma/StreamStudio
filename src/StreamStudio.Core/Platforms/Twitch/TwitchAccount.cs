using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>Why connecting Twitch didn't work, so the Connect Twitch page can say what to do.</summary>
public enum TwitchConnectProblem
{
    None,

    /// <summary>What she pasted can't be a Client ID.</summary>
    ClientIdFormat,

    /// <summary>Twitch doesn't know that Client ID (for example, it's the Client Secret, or the app was deleted).</summary>
    ClientIdRefused,

    /// <summary>The app on Twitch is "Confidential"; this sign-in needs a "Public" one.</summary>
    ConfidentialApp,

    /// <summary>Twitch doesn't accept Stream Studio's own app (it doesn't know it, or it's "Confidential"): nothing she pasted.</summary>
    BuiltInRefused,

    /// <summary>She pressed Decline on Twitch.</summary>
    Denied,

    /// <summary>While connected, she approved the code on another Twitch account: nothing was switched.</summary>
    DifferentAccount,

    /// <summary>The code ran out before she approved it.</summary>
    Expired,

    NoInternet,

    /// <summary>Twitch is busy or having a problem.</summary>
    TwitchBusy,

    /// <summary>Twitch said no for another reason.</summary>
    TwitchSaidNo,
}

/// <summary>Her Twitch connection, for the Connect Twitch page. Never holds a token or the device code.</summary>
/// <param name="Login">Her Twitch name once she has connected (also kept while she needs to connect again).</param>
/// <param name="HasClientId">A Client ID is ready to connect with (Stream Studio's own, or the one she saved), so she doesn't need to register an app.</param>
/// <param name="UserCode">While connecting: the code Twitch shows her, to check it's the same one.</param>
/// <param name="ActivateUri">While connecting: where she approves it, only when it's an https address on twitch.tv.</param>
/// <param name="CodeExpiresAt">While connecting: when the code runs out.</param>
/// <param name="Problem">Why the last try didn't work, until she tries again.</param>
/// <param name="Approving">
/// She's connected and is connecting again to approve more permissions (0.12.0, for alerts). Her sign-in keeps working
/// until the new one is approved.
/// </param>
/// <param name="UsesBuiltInClientId">
/// The Client ID she connects with is Stream Studio's own (<see cref="TwitchClientId.BuiltIn"/>), not an app she registered
/// herself. Only ever true when a build has one.
/// </param>
public sealed record TwitchAccountStatus(
    ChannelConnection Connection,
    string? Login = null,
    bool HasClientId = false,
    string? UserCode = null,
    string? ActivateUri = null,
    DateTimeOffset? CodeExpiresAt = null,
    TwitchConnectProblem Problem = TwitchConnectProblem.None,
    bool Approving = false,
    bool UsesBuiltInClientId = false);

/// <summary>The permissions to ask Twitch for besides the stream title's: the ones her alerts need (0.12.0).</summary>
public interface ITwitchScopeNeeds
{
    IReadOnlyList<string> Needed { get; }
}

/// <summary>
/// Her Twitch sign-in for the viewer count and stream title (0.11.0), and alerts (0.12.0), with Stream Studio's own
/// Client ID (or the Client ID of an app she registered herself) and Twitch's Device Code Grant Flow: no client secret,
/// no web server, no port. Nothing is sent to Twitch until she connects, and nothing after she disconnects.
/// </summary>
public interface ITwitchAccount
{
    TwitchAccountStatus Status { get; }

    /// <summary>The permissions she approved, once Twitch has said (null until then, and while she isn't connected).</summary>
    IReadOnlySet<string>? Scopes { get; }

    /// <summary>Raised on any thread when <see cref="Status"/> or <see cref="Scopes"/> changes.</summary>
    event EventHandler? Changed;

    /// <summary>
    /// Starts connecting with this Client ID (or the saved one, then Stream Studio's own, when it's blank): Twitch gives a
    /// code, she approves it in her browser, and the app checks every few seconds until she has. Starting again starts
    /// over. While she's connected, it connects again with the Client ID she's connected with to approve the permissions
    /// her alerts need; her sign-in keeps working until the new one is approved.
    /// </summary>
    void StartConnect(string? clientId = null);

    /// <summary>Stops waiting for her to approve the code.</summary>
    void CancelConnect();

    /// <summary>
    /// Deletes her sign-in here, then takes it back on Twitch's side (the last request sent). The Client ID stays saved.
    /// True when Twitch confirmed it, or it was already gone.
    /// </summary>
    Task<bool> DisconnectAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Keeps her Twitch sign-in: connects with the device code flow, checks it with Twitch when Stream Studio starts and every
/// hour (Twitch requires that), renews it when Twitch says it has run out, and deletes it when she disconnects. The tokens
/// live in secrets.dat (encrypted for her Windows account and masked in every log); nothing here logs a token, the device
/// code or the Client ID.
/// </summary>
internal sealed class TwitchAccount : ITwitchAccount, IDisposable
{
    internal static readonly TimeSpan ValidateEvery = TimeSpan.FromHours(1);
    internal static readonly TimeSpan RetryAfterTrouble = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan ValidateRetry = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaxInterval = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan SlowDownStep = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan MinCodeLife = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan MaxCodeLife = TimeSpan.FromHours(1);
    internal const int UnknownAnswersAllowed = 3;
    internal const int ValidateTries = 3;

    private readonly TwitchApi _api;
    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly ISecretRegistry _masker;
    private readonly TimeProvider _time;
    private readonly ILogger<TwitchAccount> _logger;
    private readonly ITwitchScopeNeeds? _needs;
    private readonly string? _builtIn;
    private readonly object _gate = new();

    // Saving or deleting the sign-in happens one at a time: connecting, renewing, losing it and disconnecting.
    private readonly SemaphoreSlim _change = new(1, 1);
    private TwitchAccountStatus _status;
    private TwitchSession? _session;
    private IReadOnlySet<string>? _scopes;
    private int _signIns;
    private CancellationTokenSource? _sessionStop;
    private CancellationTokenSource? _flow;
    private int _round;
    private bool _started;
    private bool _disposed;

    /// <param name="needs">The permissions her alerts need, asked for on top of the stream title's (none when null).</param>
    /// <param name="builtInClientId">
    /// Stream Studio's own Client ID, which she connects with unless she saved one of her own (none when null or blank:
    /// then she registers an app first, the way a fork without a Twitch app of its own does).
    /// </param>
    public TwitchAccount(
        TwitchApi api,
        ISettingsService settings,
        ISecretStore secrets,
        ISecretRegistry masker,
        TimeProvider time,
        ILogger<TwitchAccount> logger,
        ITwitchScopeNeeds? needs = null,
        string? builtInClientId = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(masker);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _api = api;
        _settings = settings;
        _secrets = secrets;
        _masker = masker;
        _time = time;
        _logger = logger;
        _needs = needs;
        _builtIn = TwitchClientId.Normalize(builtInClientId);

        var saved = Saved();
        masker.Register(saved.ClientId);
        masker.Register(_builtIn);
        var access = secrets.Get(TwitchSecretNames.AccessToken);
        var refresh = secrets.Get(TwitchSecretNames.RefreshToken);
        masker.Register(access);
        masker.Register(refresh);
        if (saved.ClientId is not null && saved.UserId is not null && !string.IsNullOrEmpty(access) && !string.IsNullOrEmpty(refresh))
        {
            _session = new TwitchSession(saved.ClientId, saved.UserId, saved.Login, access, refresh);
            _sessionStop = new CancellationTokenSource();
            _status = Connected(saved.Login);
        }
        else
        {
            _status = Resting();
        }
    }

    public TwitchAccountStatus Status { get { lock (_gate) return _status; } }

    public IReadOnlySet<string>? Scopes { get { lock (_gate) return _scopes; } }

    public event EventHandler? Changed;

    /// <summary>Her sign-in while she's connected, or null. Never shown or logged.</summary>
    internal TwitchSession? Session { get { lock (_gate) return _session; } }

    /// <summary>How many times she has signed in (or approved more) since Stream Studio started. Renewals don't count.</summary>
    internal int SignIns { get { lock (_gate) return _signIns; } }

    /// <summary>
    /// Stream Studio started: checks a saved sign-in with Twitch now (then every hour), or deletes a leftover token when
    /// there's no sign-in to go with it.
    /// </summary>
    internal void Start()
    {
        CancellationToken keep;
        lock (_gate)
        {
            if (_disposed || _started) return;
            _started = true;
            keep = _session is not null && _sessionStop is not null ? _sessionStop.Token : CancellationToken.None;
        }

        if (keep.CanBeCanceled)
        {
            Task.Run(() => KeepAsync(validateNow: true, keep)).FireAndLog(_logger, "KeepAsync");
            return;
        }

        _change.Wait();
        try
        {
            lock (_gate)
            {
                if (_session is not null) return;
            }

            DeleteTokens();
        }
        finally
        {
            _change.Release();
        }
    }

    /// <summary>Stream Studio is stopping: stops connecting and checking. Nothing is deleted.</summary>
    internal void Stop()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _round++;
            _flow?.Cancel();
            _flow = null;
            _sessionStop?.Cancel();
        }
    }

    public void Dispose() => Stop();

    public void StartConnect(string? clientId = null)
    {
        string? id;
        int round;
        CancellationToken token = default;
        bool changed;
        var scopes = ScopesToAsk();
        lock (_gate)
        {
            if (_disposed) return;

            // Connected: she connects again with the same Client ID to approve more permissions.
            var approving = _session is not null;
            id = approving ? _session!.ClientId : string.IsNullOrWhiteSpace(clientId) ? Saved().ClientId ?? _builtIn : TwitchClientId.Normalize(clientId);
            round = ++_round;
            _flow?.Cancel();
            _flow = null;
            if (id is null)
            {
                changed = SetLocked(Resting(TwitchConnectProblem.ClientIdFormat));
            }
            else
            {
                var flow = _flow = new CancellationTokenSource();
                token = flow.Token;
                changed = SetLocked(approving
                    ? Connected(_session!.Login) with { Approving = true }
                    : new TwitchAccountStatus(ChannelConnection.Connecting, HasClientId: Saved().ClientId is not null || _builtIn is not null, UsesBuiltInClientId: IsBuiltIn(id)));
            }
        }

        if (changed) RaiseChanged();
        if (id is { } accepted) _ = Task.Run(() => ConnectAsync(accepted, scopes, round, token));
    }

    public void CancelConnect()
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed || _flow is null) return;
            _round++;
            _flow.Cancel();
            _flow = null;
            changed = SetLocked(IdleLocked());
        }

        _logger.LogInformation("Twitch: connecting cancelled.");
        if (changed) RaiseChanged();
    }

    public async Task<bool> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        TwitchSession? session;
        lock (_gate)
        {
            if (_disposed) return false;
            _round++;
            _flow?.Cancel();
            _flow = null;

            // From here nothing new is sent with this sign-in; a renewal in flight stops.
            session = _session;
            _session = null;
            _scopes = null;
            _sessionStop?.Cancel();
            _sessionStop = null;
        }

        bool changed;
        await _change.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // A renewal that finished just before this saved newer tokens: those are the ones to take back.
            if (session is not null && _secrets.Get(TwitchSecretNames.AccessToken) is { Length: > 0 } latest) session = session with { AccessToken = latest };

            // Settings first: if Stream Studio stopped between these, it deletes the leftover tokens when it starts.
            _settings.Update(static settings =>
            {
                var twitch = settings.Twitch ??= new TwitchAccountSettings();
                twitch.UserId = null;
                twitch.Login = null;
            });
            DeleteTokens();
            lock (_gate) changed = SetLocked(Resting());
        }
        finally
        {
            _change.Release();
        }

        _logger.LogInformation("Twitch disconnected: the sign-in was deleted from this PC.");
        if (changed) RaiseChanged();
        if (session is null) return true;

        // The last request: Twitch takes the sign-in back. "Invalid token" (or an app that's gone) means it already was.
        var reply = await _api.RevokeAsync(session.ClientId, session.AccessToken, cancellationToken).ConfigureAwait(false);
        if (reply.Ok || reply.Kind is TwitchReplyKind.BadRequest or TwitchReplyKind.NotFound) return true;
        _logger.LogInformation("Twitch: couldn't take the sign-in back on Twitch's side ({Kind}); it's deleted here and runs out by itself.", reply.Kind);
        return false;
    }

    /// <summary>
    /// Sends a request with her sign-in. When Twitch says the sign-in has run out (401), renews it once and sends the
    /// request again. Sends nothing when she isn't connected.
    /// </summary>
    internal async Task<TwitchReply<T>> CallAsync<T>(Func<TwitchSession, CancellationToken, Task<TwitchReply<T>>> call, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = Session;
        if (session is null) return TwitchReply<T>.Of(NoSession());
        var reply = await call(session, cancellationToken).ConfigureAwait(false);
        if (reply.Kind != TwitchReplyKind.Unauthorized) return reply;

        var renewed = await RenewAsync(session, cancellationToken).ConfigureAwait(false);
        if (renewed != TwitchReplyKind.Ok) return TwitchReply<T>.Of(renewed);
        session = Session;
        if (session is null) return TwitchReply<T>.Of(TwitchReplyKind.SignInLost);
        return await call(session, cancellationToken).ConfigureAwait(false);
    }

    private TwitchReplyKind NoSession()
    {
        lock (_gate) return _status.Connection == ChannelConnection.NeedsReconnect ? TwitchReplyKind.SignInLost : TwitchReplyKind.NotConnected;
    }

    private async Task ConnectAsync(string clientId, string scopes, int round, CancellationToken cancellationToken)
    {
        try
        {
            _masker.Register(clientId);
            _logger.LogInformation("Twitch: asking for a sign-in code.");
            var start = await _api.StartDeviceAsync(clientId, scopes, cancellationToken).ConfigureAwait(false);
            if (!start.Ok)
            {
                Fail(round, ForClient(clientId, StartProblem(start)));
                return;
            }

            var device = start.Value!;
            _masker.Register(device.DeviceCode);
            cancellationToken.ThrowIfCancellationRequested();
            SaveClientId(clientId);
            var life = device.ExpiresIn < MinCodeLife ? MinCodeLife : device.ExpiresIn > MaxCodeLife ? MaxCodeLife : device.ExpiresIn;
            var expiresAt = _time.GetUtcNow() + life;
            if (!ShowCode(round, clientId, device, expiresAt)) return;
            _logger.LogInformation("Twitch: waiting for the sign-in to be approved (the code lasts {Minutes} minutes).", (int)Math.Ceiling(life.TotalMinutes));

            var tokens = await WaitForApprovalAsync(clientId, scopes, device, expiresAt, round, cancellationToken).ConfigureAwait(false);
            if (tokens is null) return;
            _masker.Register(tokens.AccessToken);
            _masker.Register(tokens.RefreshToken);

            var info = await CheckNewSignInAsync(tokens, round, cancellationToken).ConfigureAwait(false);
            if (info is null) return;
            await FinishAsync(round, clientId, info, tokens).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Twitch: connecting stopped because of an error.");
            Fail(round, TwitchConnectProblem.TwitchSaidNo);
        }
    }

    private static TwitchConnectProblem StartProblem(TwitchReply<TwitchDeviceCode> reply) => reply.Kind switch
    {
        TwitchReplyKind.Offline => TwitchConnectProblem.NoInternet,
        TwitchReplyKind.RateLimited or TwitchReplyKind.ServerError => TwitchConnectProblem.TwitchBusy,
        TwitchReplyKind.BadRequest or TwitchReplyKind.Unauthorized or TwitchReplyKind.Forbidden or TwitchReplyKind.NotFound =>
            reply.Says("secret") ? TwitchConnectProblem.ConfidentialApp : TwitchConnectProblem.ClientIdRefused,
        _ => TwitchConnectProblem.TwitchSaidNo,
    };

    /// <summary>A problem with the Client ID is about Stream Studio's own app, not about something she pasted, when that's the one tried.</summary>
    private TwitchConnectProblem ForClient(string clientId, TwitchConnectProblem problem) =>
        (problem is TwitchConnectProblem.ClientIdRefused or TwitchConnectProblem.ConfidentialApp) && IsBuiltIn(clientId)
            ? TwitchConnectProblem.BuiltInRefused
            : problem;

    /// <summary>Asks Twitch at the pace it gave until she approves, declines, or the code runs out. Null: it stopped (and said why).</summary>
    private async Task<TwitchTokens?> WaitForApprovalAsync(string clientId, string scopes, TwitchDeviceCode device, DateTimeOffset expiresAt, int round, CancellationToken cancellationToken)
    {
        var interval = device.Interval < MinInterval ? MinInterval : device.Interval > MaxInterval ? MaxInterval : device.Interval;
        var wait = interval;
        var unknown = 0;
        while (true)
        {
            var left = expiresAt - _time.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                Fail(round, TwitchConnectProblem.Expired);
                return null;
            }

            await Task.Delay(wait < left ? wait : left, _time, cancellationToken).ConfigureAwait(false);
            if (_time.GetUtcNow() >= expiresAt)
            {
                Fail(round, TwitchConnectProblem.Expired);
                return null;
            }

            var poll = await _api.PollDeviceTokenAsync(clientId, device.DeviceCode, scopes, cancellationToken).ConfigureAwait(false);
            if (poll.Ok) return poll.Value;
            wait = interval;
            switch (poll.Kind)
            {
                case TwitchReplyKind.BadRequest or TwitchReplyKind.Unauthorized or TwitchReplyKind.Forbidden or TwitchReplyKind.NotFound:
                    if (poll.Says("pending")) break;
                    if (poll.Says("slow_down") || poll.Says("slow down"))
                    {
                        interval = interval + SlowDownStep > MaxInterval ? MaxInterval : interval + SlowDownStep;
                        wait = interval;
                        break;
                    }

                    var problem = poll.Says("denied") || poll.Says("declined") ? TwitchConnectProblem.Denied
                        : poll.Says("expired") || poll.Says("invalid device code") ? TwitchConnectProblem.Expired
                        : poll.Says("secret") ? TwitchConnectProblem.ConfidentialApp
                        : ++unknown >= UnknownAnswersAllowed ? TwitchConnectProblem.TwitchSaidNo
                        : TwitchConnectProblem.None;
                    if (problem == TwitchConnectProblem.None) break;
                    Fail(round, ForClient(clientId, problem));
                    return null;
                case TwitchReplyKind.RateLimited:
                    wait = TwitchWaits.UntilReset(poll.RateLimit, _time.GetUtcNow(), interval, MaxInterval);
                    break;
                case TwitchReplyKind.Unexpected:
                    if (++unknown < UnknownAnswersAllowed) break;
                    Fail(round, TwitchConnectProblem.TwitchSaidNo);
                    return null;
                default:
                    // No internet, or a problem at Twitch: keep asking, a little less often, until the code runs out.
                    wait = interval + interval > MaxInterval ? MaxInterval : interval + interval;
                    break;
            }
        }
    }

    /// <summary>Asks Twitch who the new sign-in is for. Null: it couldn't (and said why); the tokens aren't kept.</summary>
    private async Task<TwitchTokenInfo?> CheckNewSignInAsync(TwitchTokens tokens, int round, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var check = await _api.ValidateAsync(tokens.AccessToken, cancellationToken).ConfigureAwait(false);
            if (check.Ok) return check.Value;
            if (attempt >= ValidateTries || check.Kind is TwitchReplyKind.BadRequest or TwitchReplyKind.Unauthorized or TwitchReplyKind.Forbidden or TwitchReplyKind.NotFound)
            {
                Fail(round, check.Kind switch
                {
                    TwitchReplyKind.Offline => TwitchConnectProblem.NoInternet,
                    TwitchReplyKind.RateLimited or TwitchReplyKind.ServerError => TwitchConnectProblem.TwitchBusy,
                    _ => TwitchConnectProblem.TwitchSaidNo,
                });
                return null;
            }

            await Task.Delay(ValidateRetry, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task FinishAsync(int round, string clientId, TwitchTokenInfo info, TwitchTokens tokens)
    {
        var changed = false;
        var connected = false;
        var stillConnected = false;
        var otherAccount = false;
        bool dropped;
        TwitchSession? before;
        CancellationToken keep = default;
        await _change.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                // Stream Studio is closing: nothing new starts.
                if (_disposed) return;

                // Cancelled or started again meanwhile: these tokens aren't kept.
                dropped = round != _round;

                // The sign-in this one replaces, when she connected again to approve more permissions.
                before = _session;

                // Approved on another Twitch account than the one she's connected with: alerts already listen for that
                // one, so nothing is switched and she stays connected as she was. (With nothing connected, any account does.)
                if (!dropped && before is not null && !string.Equals(before.UserId, info.UserId, StringComparison.Ordinal))
                {
                    otherAccount = true;
                    _flow = null;
                    changed = SetLocked(Connected(before.Login, TwitchConnectProblem.DifferentAccount));
                }
            }

            if (!dropped && !otherAccount)
            {
                // Settings first: if Stream Studio stopped between these, it starts as "Connect Twitch again" instead of
                // holding a sign-in it can't place.
                _settings.Update(settings =>
                {
                    var twitch = settings.Twitch ??= new TwitchAccountSettings();
                    twitch.ClientId = clientId;
                    twitch.UserId = info.UserId;
                    twitch.Login = info.Login;
                });
                _secrets.Set(TwitchSecretNames.RefreshToken, tokens.RefreshToken);
                _secrets.Set(TwitchSecretNames.AccessToken, tokens.AccessToken);
                lock (_gate)
                {
                    // Stream Studio is closing: what was just saved is checked with Twitch when it starts again.
                    if (_disposed) return;

                    // She cancelled, started again or disconnected while it was being saved: it's undone below.
                    dropped = round != _round || !ReferenceEquals(_session, before);
                    if (!dropped)
                    {
                        _round++;
                        _flow?.Cancel();
                        _flow = null;
                        _session = new TwitchSession(clientId, info.UserId, info.Login, tokens.AccessToken, tokens.RefreshToken);
                        _scopes = ScopeSet(info.Scopes);
                        _signIns++;
                        _sessionStop?.Cancel();
                        _sessionStop = new CancellationTokenSource();
                        keep = _sessionStop.Token;
                        changed = SetLocked(Connected(info.Login));
                        connected = true;
                    }
                }

                if (dropped)
                {
                    TwitchSession? kept;
                    lock (_gate) kept = _session;
                    if (kept is not null)
                    {
                        // She's still connected with the sign-in she had: it goes back where it was.
                        stillConnected = true;
                        _settings.Update(settings =>
                        {
                            var twitch = settings.Twitch ??= new TwitchAccountSettings();
                            twitch.ClientId = kept.ClientId;
                            twitch.UserId = kept.UserId;
                            twitch.Login = kept.Login;
                        });
                        _secrets.Set(TwitchSecretNames.RefreshToken, kept.RefreshToken);
                        _secrets.Set(TwitchSecretNames.AccessToken, kept.AccessToken);
                    }
                    else
                    {
                        _settings.Update(static settings =>
                        {
                            var twitch = settings.Twitch ??= new TwitchAccountSettings();
                            twitch.UserId = null;
                            twitch.Login = null;
                        });
                        DeleteTokens();
                    }

                    // Unless she's already connecting again, the page shows where she is now.
                    lock (_gate) changed = !_disposed && _flow is null && SetLocked(IdleLocked(_status.Problem));
                }
            }
            else if (dropped)
            {
                lock (_gate) stillConnected = _session is not null;
            }
        }
        finally
        {
            _change.Release();
        }

        if (otherAccount)
        {
            _logger.LogInformation("Twitch: the code was approved on another Twitch account than the one she's connected with, so nothing was switched.");
            if (changed) RaiseChanged();

            // That sign-in belongs to another account, so taking it back can't end the one she's still using.
            await TakeBackAsync(clientId, tokens.AccessToken).ConfigureAwait(false);
            return;
        }

        if (connected)
        {
            _logger.LogInformation(before is null ? "Twitch connected." : "Twitch connected again, with the permissions she approved.");
            RaiseChanged();
            Task.Run(() => KeepAsync(validateNow: false, keep)).FireAndLog(_logger, "KeepAsync");
            return;
        }

        if (changed) RaiseChanged();
        if (stillConnected)
        {
            // Taking it back could also end the sign-in she's still using (Twitch's docs don't say), so it runs out by itself.
            _logger.LogInformation("Twitch: the new sign-in was approved just as connecting stopped, so it wasn't kept; it runs out by itself.");
            return;
        }

        // Approved just as connecting stopped: Twitch takes that sign-in back, so it isn't left working anywhere.
        _logger.LogInformation("Twitch: the sign-in was approved just as connecting stopped, so it wasn't kept.");
        await TakeBackAsync(clientId, tokens.AccessToken).ConfigureAwait(false);
    }

    /// <summary>Asks Twitch to take back a sign-in that wasn't kept. If it can't, that sign-in runs out by itself.</summary>
    private async Task TakeBackAsync(string clientId, string accessToken)
    {
        var revoked = await _api.RevokeAsync(clientId, accessToken, CancellationToken.None).ConfigureAwait(false);
        if (!revoked.Ok && revoked.Kind is not (TwitchReplyKind.BadRequest or TwitchReplyKind.NotFound))
        {
            _logger.LogInformation("Twitch: couldn't take that sign-in back on Twitch's side ({Kind}); it runs out by itself.", revoked.Kind);
        }
    }

    /// <summary>Checks her sign-in with Twitch every hour (and soon after Stream Studio starts) while she's connected.</summary>
    private async Task KeepAsync(bool validateNow, CancellationToken cancellationToken)
    {
        try
        {
            var wait = validateNow ? TimeSpan.Zero : ValidateEvery;
            while (true)
            {
                if (wait > TimeSpan.Zero) await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                wait = await CheckAsync(cancellationToken).ConfigureAwait(false) ? ValidateEvery : RetryAfterTrouble;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Twitch: stopped checking the sign-in because of an error.");
        }
    }

    /// <returns>True when Twitch answered (whatever it said); false to try again sooner.</returns>
    private async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        var session = Session;
        if (session is null) return true;
        var reply = await _api.ValidateAsync(session.AccessToken, cancellationToken).ConfigureAwait(false);
        if (reply.Ok)
        {
            var info = reply.Value!;
            if (!string.Equals(info.UserId, session.UserId, StringComparison.Ordinal))
            {
                _logger.LogWarning("Twitch: the saved sign-in is for another account, so it was deleted.");
                await LoseAsync(session, cancellationToken).ConfigureAwait(false);
                return true;
            }

            if (info.Login is not null && !string.Equals(info.Login, session.Login, StringComparison.Ordinal))
            {
                await RenameAsync(session, info.Login, cancellationToken).ConfigureAwait(false);
            }

            KeepScopes(session, info.Scopes);
            _logger.LogDebug("Twitch: the sign-in is still good.");
            return true;
        }

        if (reply.Kind == TwitchReplyKind.Unauthorized)
        {
            var renewed = await RenewAsync(session, cancellationToken).ConfigureAwait(false);
            return renewed is TwitchReplyKind.Ok or TwitchReplyKind.SignInLost or TwitchReplyKind.NotConnected;
        }

        _logger.LogDebug("Twitch: couldn't check the sign-in this time ({Kind}).", reply.Kind);
        return false;
    }

    /// <summary>
    /// Renews the sign-in with the refresh token, which works only once: the new one is saved before anything else.
    /// Ok: renewed (here, or by a request just before). SignInLost: Twitch won't renew it, so she connects again.
    /// Anything else: it couldn't be renewed right now.
    /// </summary>
    private async Task<TwitchReplyKind> RenewAsync(TwitchSession used, CancellationToken cancellationToken)
    {
        await _change.WaitAsync(cancellationToken).ConfigureAwait(false);

        // Once the refresh token goes out, Twitch has used it up: the renewal finishes and saves the new one even when
        // whatever asked stops waiting (she left the page, or went offline). Only disconnecting or closing stops it.
        return await RenewHeldAsync(used).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The renewal, under <see cref="_change"/> (which it lets go of).</summary>
    private async Task<TwitchReplyKind> RenewHeldAsync(TwitchSession used)
    {
        var lost = false;
        var scopesChanged = false;
        try
        {
            TwitchSession? current;
            CancellationToken stop;
            lock (_gate)
            {
                current = _session;
                stop = _sessionStop?.Token ?? CancellationToken.None;
            }

            if (current is null) return NoSession();
            if (!string.Equals(current.AccessToken, used.AccessToken, StringComparison.Ordinal)) return TwitchReplyKind.Ok;

            TwitchReply<TwitchTokens> reply;
            try
            {
                reply = await _api.RefreshAsync(current.ClientId, current.RefreshToken, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // She disconnected, or Stream Studio is closing.
                return TwitchReplyKind.NotConnected;
            }

            if (reply.Ok)
            {
                var tokens = reply.Value!;
                _masker.Register(tokens.AccessToken);
                _masker.Register(tokens.RefreshToken);
                lock (_gate)
                {
                    if (!ReferenceEquals(_session, current)) return TwitchReplyKind.NotConnected;
                }

                _secrets.Set(TwitchSecretNames.RefreshToken, tokens.RefreshToken);
                _secrets.Set(TwitchSecretNames.AccessToken, tokens.AccessToken);
                lock (_gate)
                {
                    if (ReferenceEquals(_session, current))
                    {
                        _session = current with { AccessToken = tokens.AccessToken, RefreshToken = tokens.RefreshToken };

                        // Twitch's answer says what the renewed sign-in can do: after a start with a sign-in that had run
                        // out, this is the first time Stream Studio hears it (the next check is an hour away).
                        if (tokens.Scopes.Count > 0)
                        {
                            var granted = ScopeSet(tokens.Scopes);
                            scopesChanged = _scopes is null || !_scopes.SetEquals(granted);
                            if (scopesChanged) _scopes = granted;
                        }
                    }
                }

                _logger.LogInformation("Twitch: the sign-in was renewed.");
                return TwitchReplyKind.Ok;
            }

            if (reply.Kind is TwitchReplyKind.BadRequest or TwitchReplyKind.Unauthorized or TwitchReplyKind.Forbidden or TwitchReplyKind.NotFound)
            {
                _logger.LogWarning("Twitch: the sign-in couldn't be renewed (Twitch answered {Status}), so Twitch needs connecting again.", reply.Status);
                lost = Lose(current);
                return TwitchReplyKind.SignInLost;
            }

            _logger.LogDebug("Twitch: couldn't renew the sign-in this time ({Kind}).", reply.Kind);
            return reply.Kind;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Twitch: the sign-in couldn't be renewed because of an error.");
            return TwitchReplyKind.Unexpected;
        }
        finally
        {
            _change.Release();
            if (lost || scopesChanged) RaiseChanged();
        }
    }

    private async Task LoseAsync(TwitchSession session, CancellationToken cancellationToken)
    {
        bool lost;
        await _change.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lost = Lose(session);
        }
        finally
        {
            _change.Release();
        }

        if (lost) RaiseChanged();
    }

    /// <summary>
    /// Under <see cref="_change"/>: the sign-in can't be used any more. The tokens are deleted and the page says
    /// "Connect Twitch again"; her Client ID and name stay. True when the status changed.
    /// </summary>
    private bool Lose(TwitchSession session)
    {
        lock (_gate)
        {
            if (_session is null || !string.Equals(_session.AccessToken, session.AccessToken, StringComparison.Ordinal)) return false;
            _session = null;
            _scopes = null;
            _sessionStop?.Cancel();
            _sessionStop = null;
        }

        DeleteTokens();
        lock (_gate) return SetLocked(Resting());
    }

    private async Task RenameAsync(TwitchSession session, string login, CancellationToken cancellationToken)
    {
        var changed = false;
        await _change.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_session is null || !string.Equals(_session.UserId, session.UserId, StringComparison.Ordinal)) return;
            }

            _settings.Update(settings => (settings.Twitch ??= new TwitchAccountSettings()).Login = login);
            lock (_gate)
            {
                if (_session is not null)
                {
                    _session = _session with { Login = login };
                    changed = SetLocked(_status with { Login = login });
                }
            }
        }
        finally
        {
            _change.Release();
        }

        if (changed) RaiseChanged();
    }

    private void SaveClientId(string clientId)
    {
        if (string.Equals(Saved().ClientId, clientId, StringComparison.Ordinal)) return;
        _settings.Update(settings =>
        {
            var twitch = settings.Twitch ??= new TwitchAccountSettings();
            twitch.ClientId = clientId;
            twitch.UserId = null;
            twitch.Login = null;
        });
    }

    private bool ShowCode(int round, string clientId, TwitchDeviceCode device, DateTimeOffset expiresAt)
    {
        bool changed;
        lock (_gate)
        {
            if (round != _round) return false;
            var activate = TwitchLinks.SafeActivateUri(device.VerificationUri);
            changed = SetLocked(_session is { } session
                ? Connected(session.Login) with { Approving = true, UserCode = device.UserCode, ActivateUri = activate, CodeExpiresAt = expiresAt }
                : new TwitchAccountStatus(
                    ChannelConnection.Connecting,
                    HasClientId: true,
                    UserCode: device.UserCode,
                    ActivateUri: activate,
                    CodeExpiresAt: expiresAt,
                    UsesBuiltInClientId: IsBuiltIn(clientId)));
        }

        if (changed) RaiseChanged();
        return true;
    }

    private void Fail(int round, TwitchConnectProblem problem)
    {
        bool changed;
        lock (_gate)
        {
            if (round != _round) return;
            _flow = null;
            changed = SetLocked(IdleLocked(problem));
        }

        _logger.LogInformation("Twitch: connecting stopped ({Problem}).", problem);
        if (changed) RaiseChanged();
    }

    /// <summary>The permissions to ask for: changing her stream title, and what her alerts need.</summary>
    private string ScopesToAsk()
    {
        try
        {
            return TwitchScopes.Join([TwitchScopes.Broadcast, .. _needs?.Needed ?? []]);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Twitch: couldn't tell which permissions alerts need, so only the stream title's is asked for.");
            return TwitchScopes.Broadcast;
        }
    }

    /// <summary>Twitch said what the sign-in she's using can do (it checks every hour).</summary>
    private void KeepScopes(TwitchSession checkedSession, IReadOnlyList<string> scopes)
    {
        bool changed;
        lock (_gate)
        {
            // Only for the sign-in that was checked: one approved or renewed while Twitch was answering already has its own.
            if (_session is null || !string.Equals(_session.AccessToken, checkedSession.AccessToken, StringComparison.Ordinal)) return;
            var set = ScopeSet(scopes);
            changed = _scopes is null || !_scopes.SetEquals(set);
            if (changed) _scopes = set;
        }

        if (changed) RaiseChanged();
    }

    private static FrozenSet<string> ScopeSet(IEnumerable<string> scopes) =>
        scopes.Where(static scope => !string.IsNullOrWhiteSpace(scope)).ToFrozenSet(StringComparer.Ordinal);

    private void DeleteTokens()
    {
        if (_secrets.Has(TwitchSecretNames.AccessToken)) _secrets.Set(TwitchSecretNames.AccessToken, null);
        if (_secrets.Has(TwitchSecretNames.RefreshToken)) _secrets.Set(TwitchSecretNames.RefreshToken, null);
    }

    private TwitchAccountSettings Saved() => _settings.Current.Twitch ?? new TwitchAccountSettings();

    private TwitchAccountStatus Connected(string? login, TwitchConnectProblem problem = TwitchConnectProblem.None) =>
        new(ChannelConnection.Connected, login, HasClientId: true, Problem: problem, UsesBuiltInClientId: IsBuiltIn(_session?.ClientId));

    /// <summary>Under _gate: where she is when nothing is connecting. Connected (with the sign-in she has), or resting.</summary>
    private TwitchAccountStatus IdleLocked(TwitchConnectProblem problem = TwitchConnectProblem.None) =>
        _session is { } session ? Connected(session.Login, problem) : Resting(problem);

    /// <summary>
    /// Where she is when she isn't connected or connecting, from her settings: the Client ID she saved comes first, then
    /// Stream Studio's own, and with neither she has to register an app before she can connect.
    /// </summary>
    private TwitchAccountStatus Resting(TwitchConnectProblem problem = TwitchConnectProblem.None)
    {
        var saved = Saved();
        var clientId = saved.ClientId ?? _builtIn;
        var connection = clientId is null ? ChannelConnection.NotSetUp
            : saved.UserId is not null ? ChannelConnection.NeedsReconnect
            : ChannelConnection.NotConnected;
        return new TwitchAccountStatus(
            connection,
            saved.UserId is null ? null : saved.Login,
            clientId is not null,
            Problem: problem,
            UsesBuiltInClientId: IsBuiltIn(clientId));
    }

    private bool IsBuiltIn(string? clientId) => _builtIn is not null && string.Equals(clientId, _builtIn, StringComparison.Ordinal);

    // Under _gate.
    private bool SetLocked(TwitchAccountStatus status)
    {
        if (_status == status) return false;
        _status = status;
        return true;
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Something that shows the Twitch connection couldn't update.");
        }
    }
}
