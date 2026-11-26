using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>
/// Keeps her Twitch sign-in: connects with the device code flow, checks it with Twitch when Stream Studio starts and every
/// hour (Twitch requires that), renews it when Twitch says it has run out, and deletes it when she disconnects. The tokens
/// live in secrets.dat (encrypted for her Windows account and masked in every log); nothing here logs a token, the device
/// code or the Client ID. The connecting steps are in TwitchAccount.Connect.cs and the keeping-it-valid steps in TwitchAccount.Session.cs.
/// </summary>
internal sealed partial class TwitchAccount : ITwitchAccount, IDisposable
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
