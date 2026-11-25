using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Platforms.Twitch;

internal sealed partial class TwitchAccount
{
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
}
