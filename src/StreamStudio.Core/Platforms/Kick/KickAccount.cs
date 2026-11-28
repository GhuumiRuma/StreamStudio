using System.Net;
using System.Text.Json;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Platforms.Kick;

public sealed record KickAccountStatus(ChannelConnection Connection, string? Name = null, string? Problem = null);

public enum KickOperationProblem { NotConnected, SignInExpired, Unavailable, Refused, Busy }

public sealed class KickOperationException(KickOperationProblem problem) : Exception
{
    public KickOperationProblem Problem { get; } = problem;
}

public interface IKickAccount
{
    KickAccountStatus Status { get; }
    event EventHandler? Changed;
    Uri? BeginConnect(string clientId, string clientSecret, Uri redirect);
    void CancelConnect();
    Task<bool> CompleteConnectAsync(string? state, string? code, CancellationToken cancellationToken = default);
    Task<bool> DisconnectAsync(CancellationToken cancellationToken = default);
    Task<KickChannelInfo> GetChannelAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<KickCategory>> SearchCategoriesAsync(string search, CancellationToken cancellationToken = default);
    Task UpdateCategoryAsync(long categoryId, CancellationToken cancellationToken = default);
}

internal sealed record KickSession(string ClientId, string Secret, string Name, KickTokens Tokens)
{
    public override string ToString() => "Kick session";
}

internal sealed class KickAccount : IKickAccount, IDisposable
{
    private const string SecretName = "kick.account";
    private readonly KickApi _api;
    private readonly ISecretStore _secrets;
    private readonly ISecretRegistry _masker;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _operation = new(1, 1);
    private KickSession? _session;
    private Pending? _pending;
    private int _generation;
    private bool _disposed;
    private KickAccountStatus _status = new(ChannelConnection.NotSetUp);

    private sealed record Pending(KickAuthorization Authorization, string ClientId, string Secret, Uri Redirect, int Generation);

    public KickAccount(KickApi api, ISecretStore secrets, ISecretRegistry masker, TimeProvider time)
    {
        _api = api;
        _secrets = secrets;
        _masker = masker;
        _time = time;
        var saved = secrets.Get(SecretName);
        if (saved is not null)
        {
            try { _session = JsonSerializer.Deserialize<KickSession>(saved); }
            catch (JsonException) { _status = new(ChannelConnection.NeedsReconnect, Problem: "Connect Kick again."); }
            if (_session is { } session && ValidSession(session))
            {
                Register(session);
                _status = new(ChannelConnection.Connected, session.Name);
            }
            else
            {
                _session = null;
                _status = new(ChannelConnection.NeedsReconnect, Problem: "Connect Kick again.");
            }
        }
    }

    public KickAccountStatus Status { get { lock (_gate) return _status; } }
    public event EventHandler? Changed;

    public Uri? BeginConnect(string clientId, string clientSecret, Uri redirect)
    {
        clientId = clientId.Trim();
        clientSecret = clientSecret.Trim();
        if (clientId.Length is 0 or > 1024 || clientSecret.Length is 0 or > 4096
            || clientId.Any(char.IsControl) || clientSecret.Any(char.IsControl))
        {
            SetProblem("Enter your Kick app's client ID and client secret.");
            return null;
        }
        KickAuthorization authorization;
        try { authorization = KickAuthorization.Create(clientId, redirect, _time.GetUtcNow()); }
        catch (ArgumentException) { SetProblem("The local callback address isn't available."); return null; }
        _masker.Register(clientSecret);
        _masker.Register(authorization.State);
        lock (_gate)
        {
            if (_disposed || _session is not null) return null;
            _pending = new(authorization, clientId, clientSecret, redirect, ++_generation);
            _status = new(ChannelConnection.Connecting);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return authorization.Address;
    }

    public void CancelConnect()
    {
        lock (_gate)
        {
            if (_status.Connection != ChannelConnection.Connecting) return;
            _generation++;
            _pending = null;
            _status = new(ChannelConnection.NotSetUp);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> CompleteConnectAsync(string? state, string? code, CancellationToken cancellationToken = default)
    {
        Pending pending;
        lock (_gate)
        {
            if (_disposed || _pending is not { } current || !current.Authorization.TryConsume(state, _time.GetUtcNow())) return false;
            pending = current;
            _pending = null;
        }
        if (string.IsNullOrWhiteSpace(code) || code.Length > 8192 || code.Any(char.IsControl))
        {
            FinishFailure(pending.Generation, "Kick sign-in wasn't approved. Try again.");
            return false;
        }
        _masker.Register(code);
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var tokens = await _api.ExchangeAsync(pending.ClientId, pending.Secret, pending.Redirect,
                pending.Authorization.Verifier, code, cancellationToken).ConfigureAwait(false);
            var name = await _api.UserAsync(tokens.AccessToken, cancellationToken).ConfigureAwait(false);
            var session = new KickSession(pending.ClientId, pending.Secret, name, tokens);
            lock (_gate)
            {
                if (_disposed || pending.Generation != _generation) return false;
                _session = session;
                _secrets.Set(SecretName, JsonSerializer.Serialize(session));
                _status = new(ChannelConnection.Connected, name);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (KickApiException)
        {
            FinishFailure(pending.Generation, "Couldn't finish Kick sign-in. Check your app details and callback address.");
            return false;
        }
        finally { _operation.Release(); }
    }

    public async Task<bool> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            KickSession? session;
            lock (_gate)
            {
                _generation++;
                _pending = null;
                session = _session;
                _session = null;
                _secrets.Set(SecretName, null);
                _status = new(ChannelConnection.NotSetUp);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            if (session is null) return true;
            var revoked = true;
            foreach (var (token, hint) in new[] { (session.Tokens.RefreshToken, "refresh_token"), (session.Tokens.AccessToken, "access_token") })
            {
                try { await _api.RevokeAsync(token, hint, cancellationToken).ConfigureAwait(false); }
                catch (KickApiException) { revoked = false; }
            }
            return revoked;
        }
        finally { _operation.Release(); }
    }

    public Task<KickChannelInfo> GetChannelAsync(CancellationToken cancellationToken = default) =>
        CallAsync((token, ct) => _api.ChannelAsync(token, ct), cancellationToken);

    public Task<IReadOnlyList<KickCategory>> SearchCategoriesAsync(string search, CancellationToken cancellationToken = default)
    {
        search = search.Trim();
        if (search.Length is < 3 or > 100) throw new ArgumentException("Enter between 3 and 100 characters.", nameof(search));
        return CallAsync((token, ct) => _api.CategoriesAsync(token, search, ct), cancellationToken);
    }

    public async Task UpdateCategoryAsync(long categoryId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(categoryId);
        await CallAsync(async (token, ct) => { await _api.UpdateAsync(token, null, categoryId, ct).ConfigureAwait(false); return true; }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task UpdateTitleAsync(string title, CancellationToken ct) =>
        await CallAsync(async (token, inner) => { await _api.UpdateAsync(token, title, null, inner).ConfigureAwait(false); return true; }, ct).ConfigureAwait(false);

    private async Task<T> CallAsync<T>(Func<string, CancellationToken, Task<T>> call, CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            KickSession session;
            lock (_gate) session = _session ?? throw new KickOperationException(KickOperationProblem.NotConnected);
            try
            {
                if (session.Tokens.ExpiresAt <= _time.GetUtcNow().AddMinutes(1))
                    session = await RefreshAsync(session, ct).ConfigureAwait(false);
                try { return await call(session.Tokens.AccessToken, ct).ConfigureAwait(false); }
                catch (KickApiException ex) when (ex.Status == HttpStatusCode.Unauthorized)
                {
                    session = await RefreshAsync(session, ct).ConfigureAwait(false);
                    try { return await call(session.Tokens.AccessToken, ct).ConfigureAwait(false); }
                    catch (KickApiException retry) when (retry.Status == HttpStatusCode.Unauthorized)
                    {
                        ForgetExpired();
                        throw new KickOperationException(KickOperationProblem.SignInExpired);
                    }
                }
            }
            catch (KickApiException ex)
            {
                throw new KickOperationException(ex.Status switch
                {
                    HttpStatusCode.Forbidden or HttpStatusCode.BadRequest => KickOperationProblem.Refused,
                    HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError => KickOperationProblem.Busy,
                    _ => KickOperationProblem.Unavailable,
                });
            }
        }
        finally { _operation.Release(); }
    }

    private async Task<KickSession> RefreshAsync(KickSession session, CancellationToken ct)
    {
        KickTokens tokens;
        try { tokens = await _api.RefreshAsync(session.ClientId, session.Secret, session.Tokens.RefreshToken, ct).ConfigureAwait(false); }
        catch (KickApiException ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            ForgetExpired();
            throw new KickOperationException(KickOperationProblem.SignInExpired);
        }
        var updated = session with { Tokens = tokens };
        lock (_gate)
        {
            _session = updated;
            _secrets.Set(SecretName, JsonSerializer.Serialize(updated));
        }
        return updated;
    }

    private void ForgetExpired()
    {
        lock (_gate)
        {
            _session = null;
            _secrets.Set(SecretName, null);
            _status = new(ChannelConnection.NeedsReconnect, Problem: "Your Kick sign-in has ended. Connect again.");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool ValidSession(KickSession session) =>
        !string.IsNullOrWhiteSpace(session.ClientId) && !string.IsNullOrWhiteSpace(session.Secret)
        && !string.IsNullOrWhiteSpace(session.Name) && session.Tokens is not null
        && !string.IsNullOrWhiteSpace(session.Tokens.AccessToken) && !string.IsNullOrWhiteSpace(session.Tokens.RefreshToken);

    private void Register(KickSession session)
    {
        _masker.Register(session.Secret);
        _masker.Register(session.Tokens.AccessToken);
        _masker.Register(session.Tokens.RefreshToken);
    }

    private void SetProblem(string problem)
    {
        lock (_gate) _status = _status with { Problem = problem };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void FinishFailure(int generation, string problem)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation) return;
            _status = new(ChannelConnection.NotSetUp, Problem: problem);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _generation++; _pending = null; }
    }
}
