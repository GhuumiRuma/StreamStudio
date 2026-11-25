using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Platforms.Twitch;

internal sealed partial class TwitchAccount
{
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
}
