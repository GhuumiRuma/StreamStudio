using System.Text.Json;
using System.Net;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Platforms.YouTube;

public sealed record YouTubeAccountStatus(ChannelConnection Connection, string? Name = null, string? Problem = null);

public sealed record YouTubeAppCredentials(string ClientId, string ClientSecret)
{
    public override string ToString() => "YouTube app credentials";
}

public interface IYouTubeAccount
{
    YouTubeAccountStatus Status { get; }
    YouTubeAppCredentials? SavedCredentials { get; }
    string? SelectedBroadcastId { get; }
    event EventHandler? Changed;
    Uri? BeginConnect(string clientId, string clientSecret, Uri redirect);
    void CancelConnect();
    Task<bool> CompleteConnectAsync(string? state, string? code, CancellationToken cancellationToken = default);
    Task<bool> DisconnectAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<YouTubeBroadcast>> GetBroadcastsAsync(CancellationToken cancellationToken = default);
    Task SelectBroadcastAsync(string id, CancellationToken cancellationToken = default);
}

internal sealed record YouTubeSession(string ClientId, string Secret, string Name, YouTubeTokens Tokens, string? BroadcastId = null)
{
    public override string ToString() => "YouTube session";
}

internal sealed class YouTubeAccount : IYouTubeAccount, IDisposable
{
    private const string SecretName = "youtube.account";
    private const string CredentialsSecretName = "youtube.app";
    private readonly YouTubeApi _api;
    private readonly ISecretStore _secrets;
    private readonly ISecretRegistry _masker;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _operation = new(1, 1);
    private YouTubeSession? _session;
    private YouTubeAppCredentials? _credentials;
    private Pending? _pending;
    private int _generation;
    private bool _disposed;
    private YouTubeAccountStatus _status = new(ChannelConnection.NotSetUp);

    private sealed record Pending(YouTubeAuthorization Authorization, string ClientId, string Secret, Uri Redirect, int Generation);

    public YouTubeAccount(YouTubeApi api, ISecretStore secrets, ISecretRegistry masker, TimeProvider time)
    {
        _api = api;
        _secrets = secrets;
        _masker = masker;
        _time = time;
        _credentials = ReadCredentials(secrets.Get(CredentialsSecretName));
        Register(_credentials);
        _status = Resting();
        var saved = secrets.Get(SecretName);
        if (saved is not null)
        {
            try { _session = JsonSerializer.Deserialize<YouTubeSession>(saved); }
            catch (JsonException) { _session = null; }
            if (_session is { } existing && NormalizeCredentials(existing.ClientId, existing.Secret) is { } migrated
                && _credentials is null)
            {
                SaveCredentials(migrated);
            }
            if (_session is { } session && ValidSession(session))
            {
                Register(session);
                _status = new(ChannelConnection.Connected, session.Name);
            }
            else
            {
                _session = null;
                _status = new(ChannelConnection.NeedsReconnect, Problem: "Connect YouTube again.");
            }
        }
    }

    public YouTubeAccountStatus Status { get { lock (_gate) return _status; } }
    public YouTubeAppCredentials? SavedCredentials { get { lock (_gate) return _credentials; } }
    public string? SelectedBroadcastId { get { lock (_gate) return _session?.BroadcastId; } }
    public event EventHandler? Changed;

    public Uri? BeginConnect(string clientId, string clientSecret, Uri redirect)
    {
        var credentials = NormalizeCredentials(clientId, clientSecret);
        if (credentials is null)
        {
            SetProblem("Enter your Google app's client ID and client secret.");
            return null;
        }
        clientId = credentials.ClientId;
        clientSecret = credentials.ClientSecret;
        YouTubeAuthorization authorization;
        try { authorization = YouTubeAuthorization.Create(clientId, redirect, _time.GetUtcNow()); }
        catch (ArgumentException) { SetProblem("The local callback address isn't available."); return null; }
        _masker.Register(clientId);
        _masker.Register(clientSecret);
        _masker.Register(authorization.State);
        lock (_gate)
        {
            if (_disposed || _session is not null) return null;
            SaveCredentials(credentials);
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
            _status = Resting();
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
            FinishFailure(pending.Generation);
            return false;
        }
        _masker.Register(code);
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var tokens = await _api.ExchangeAsync(pending.ClientId, pending.Secret, pending.Redirect,
                pending.Authorization.Verifier, code, cancellationToken).ConfigureAwait(false);
            var name = await _api.ChannelNameAsync(tokens.AccessToken, cancellationToken).ConfigureAwait(false);
            var session = new YouTubeSession(pending.ClientId, pending.Secret, name, tokens);
            lock (_gate)
            {
                if (_disposed || pending.Generation != _generation) return false;
                _secrets.Set(SecretName, JsonSerializer.Serialize(session));
                _session = session;
                _status = new(ChannelConnection.Connected, name);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (YouTubeApiException)
        {
            FinishFailure(pending.Generation);
            return false;
        }
        finally { _operation.Release(); }
    }

    public async Task<bool> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            YouTubeSession? session;
            lock (_gate)
            {
                _generation++;
                _pending = null;
                session = _session;
                _secrets.Set(SecretName, null);
                _session = null;
                _status = Resting();
            }
            Changed?.Invoke(this, EventArgs.Empty);
            if (session is null) return true;
            try { await _api.RevokeAsync(session.Tokens.RefreshToken, cancellationToken).ConfigureAwait(false); return true; }
            catch (YouTubeApiException) { return false; }
        }
        finally { _operation.Release(); }
    }

    internal async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try { return await GetAccessTokenLockedAsync(ct).ConfigureAwait(false); }
        finally { _operation.Release(); }
    }

    private async Task<string> GetAccessTokenLockedAsync(CancellationToken ct, bool forceRefresh = false)
    {
        YouTubeSession session;
        lock (_gate) session = _session ?? throw new InvalidOperationException("YouTube is not connected.");
        if (!forceRefresh && session.Tokens.ExpiresAt > _time.GetUtcNow().AddMinutes(1)) return session.Tokens.AccessToken;
        YouTubeTokens tokens;
        try
        {
            tokens = await _api.RefreshAsync(session.ClientId, session.Secret, session.Tokens.RefreshToken, ct).ConfigureAwait(false);
        }
        catch (YouTubeApiException ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            ForgetExpired();
            throw;
        }
        var updated = session with { Tokens = tokens };
        lock (_gate)
        {
            _secrets.Set(SecretName, JsonSerializer.Serialize(updated));
            _session = updated;
        }
        return tokens.AccessToken;
    }

    public async Task<IReadOnlyList<YouTubeBroadcast>> GetBroadcastsAsync(CancellationToken cancellationToken = default) =>
        await CallAsync((token, ct) => _api.BroadcastsAsync(token, ct), cancellationToken).ConfigureAwait(false);

    public async Task SelectBroadcastAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        int generation;
        lock (_gate) generation = _generation;
        var broadcasts = await GetBroadcastsAsync(cancellationToken).ConfigureAwait(false);
        if (!broadcasts.Any(b => b.Id == id)) throw new YouTubeApiException();
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                var session = _session;
                if (session is null || generation != _generation) throw new InvalidOperationException("YouTube account changed.");
                var updated = session with { BroadcastId = id };
                _secrets.Set(SecretName, JsonSerializer.Serialize(updated));
                _session = updated;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        finally { _operation.Release(); }
    }

    internal async Task<YouTubeVideo> GetSelectedVideoAsync(CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var id = SelectedBroadcastId ?? throw new InvalidOperationException("Choose a YouTube broadcast first.");
            return await CallLockedAsync((token, inner) => _api.VideoAsync(token, id, inner), ct).ConfigureAwait(false);
        }
        finally { _operation.Release(); }
    }

    internal async Task<string> UpdateSelectedTitleAsync(string title, CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var id = SelectedBroadcastId ?? throw new InvalidOperationException("Choose a YouTube broadcast first.");
            await CallLockedAsync(async (token, inner) =>
            {
                await _api.UpdateTitleAsync(token, id, title, inner).ConfigureAwait(false);
                return true;
            }, ct).ConfigureAwait(false);
            return (await CallLockedAsync((token, inner) => _api.VideoAsync(token, id, inner), ct).ConfigureAwait(false)).Title;
        }
        finally { _operation.Release(); }
    }

    internal Task<YouTubeChatPage> GetChatAsync(string chatId, string? page, CancellationToken ct) =>
        CallAsync((token, inner) => _api.ChatAsync(token, chatId, page, inner), ct);

    private async Task<T> CallAsync<T>(Func<string, CancellationToken, Task<T>> call, CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try { return await CallLockedAsync(call, ct).ConfigureAwait(false); }
        finally { _operation.Release(); }
    }

    private async Task<T> CallLockedAsync<T>(Func<string, CancellationToken, Task<T>> call, CancellationToken ct)
    {
        var token = await GetAccessTokenLockedAsync(ct).ConfigureAwait(false);
        try { return await call(token, ct).ConfigureAwait(false); }
        catch (YouTubeApiException ex) when (ex.Status == HttpStatusCode.Unauthorized)
        {
            token = await GetAccessTokenLockedAsync(ct, forceRefresh: true).ConfigureAwait(false);
            try { return await call(token, ct).ConfigureAwait(false); }
            catch (YouTubeApiException retry) when (retry.Status == HttpStatusCode.Unauthorized)
            {
                ForgetExpired();
                throw;
            }
        }
    }

    private void ForgetExpired()
    {
        lock (_gate)
        {
            _secrets.Set(SecretName, null);
            _session = null;
            _status = new(ChannelConnection.NeedsReconnect, Problem: "Your YouTube sign-in has ended. Connect again.");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool ValidSession(YouTubeSession session) =>
        NormalizeCredentials(session.ClientId, session.Secret) is not null
        && !string.IsNullOrWhiteSpace(session.Name) && session.Tokens is not null
        && !string.IsNullOrWhiteSpace(session.Tokens.AccessToken) && !string.IsNullOrWhiteSpace(session.Tokens.RefreshToken);

    private void Register(YouTubeSession session)
    {
        Register(NormalizeCredentials(session.ClientId, session.Secret));
        _masker.Register(session.Tokens.AccessToken);
        _masker.Register(session.Tokens.RefreshToken);
    }

    private void Register(YouTubeAppCredentials? credentials)
    {
        _masker.Register(credentials?.ClientId);
        _masker.Register(credentials?.ClientSecret);
    }

    private static YouTubeAppCredentials? ReadCredentials(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            var saved = JsonSerializer.Deserialize<YouTubeAppCredentials>(json);
            return saved is null ? null : NormalizeCredentials(saved.ClientId, saved.ClientSecret);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static YouTubeAppCredentials? NormalizeCredentials(string? clientId, string? clientSecret)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret)) return null;
        var id = clientId.Trim();
        var secret = clientSecret.Trim();
        if (id.Length > 1024 || secret.Length > 4096 || id.Any(char.IsControl) || secret.Any(char.IsControl)) return null;
        return new(id, secret);
    }

    private void SaveCredentials(YouTubeAppCredentials credentials)
    {
        Register(credentials);
        _credentials = credentials;
        _secrets.Set(CredentialsSecretName, JsonSerializer.Serialize(credentials));
    }

    private void SetProblem(string problem)
    {
        lock (_gate) _status = _status with { Problem = problem };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void FinishFailure(int generation)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation) return;
            _status = Resting("Couldn't finish YouTube sign-in. Check your Google app details and try again.");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private YouTubeAccountStatus Resting(string? problem = null) =>
        new(_credentials is null ? ChannelConnection.NotSetUp : ChannelConnection.NotConnected, Problem: problem);

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _generation++; _pending = null; }
    }
}
