using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Common;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>Whether Stream Studio is listening to Twitch for alerts, for the Alerts page.</summary>
public enum AlertsListening
{
    /// <summary>Alerts are off, or every kind of alert is off.</summary>
    Off,

    /// <summary>Twitch isn't connected, or needs connecting again.</summary>
    NotConnected,

    /// <summary>Twitch is saying what she approved (a moment after Stream Studio starts).</summary>
    Checking,

    /// <summary>Every kind that's on needs a permission she hasn't approved yet.</summary>
    NeedsApproval,

    /// <summary>Alerts listen only while she's live, and she isn't live on Twitch.</summary>
    WaitingForLive,

    Connecting,
    Listening,

    /// <summary>The connection was lost: it tries again by itself.</summary>
    Reconnecting,

    /// <summary>Twitch refused every kind it was asked for. It tries again when her alerts or her permissions change.</summary>
    Refused,
}

/// <summary>Where alerts are, for the Alerts page.</summary>
/// <param name="Missing">Permissions (Twitch's names) that the kinds that are on need and she hasn't approved.</param>
/// <param name="Refused">Kinds that are on but Twitch refused to send, or stopped sending.</param>
public sealed record AlertsStatus(AlertsListening Listening, IReadOnlyList<string> Missing, IReadOnlyList<AlertKind> Refused)
{
    public static AlertsStatus Off { get; } = new(AlertsListening.Off, [], []);

    public bool Same(AlertsStatus other) =>
        other is not null && Listening == other.Listening && Missing.SequenceEqual(other.Missing) && Refused.SequenceEqual(other.Refused);
}

/// <summary>
/// Twitch events, turned into alerts (0.12.0).
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when <see cref="Status"/> changes.
/// </summary>
public interface ITwitchAlerts : INotifyChanged
{
    AlertsStatus Status { get; }
    string? SoundRewardProblem => null;
}

/// <summary>The permissions her alerts need, from her alert settings, for <see cref="TwitchAccount"/> to ask for.</summary>
internal sealed class AlertScopeNeeds(IStudioStateProvider studio) : ITwitchScopeNeeds
{
    public IReadOnlyList<string> Needed => studio.Current.Alerts is { SoundRewardsEnabled: true } alerts
        ? [.. AlertCatalog.ScopesNeeded(alerts), TwitchScopes.Redemptions, TwitchScopes.ManageRedemptions]
        : AlertCatalog.ScopesNeeded(studio.Current.Alerts);
}

/// <summary>
/// Listens to Twitch (EventSub) while alerts are on, Twitch is connected, she has approved what they need, and she's live
/// on Twitch (the same live test as the viewer count), or whenever Stream Studio is open if she chose that. It subscribes
/// only to the kinds that are on and approved, takes a kind's subscription back from Twitch as soon as that kind is turned
/// off, and hands each event to the alert queue. Nothing is sent to Twitch while alerts are off. Never logs a name or a message.
/// </summary>
internal sealed class TwitchAlerts : ITwitchAlerts, IAsyncDisposable
{
    internal const int SubscribeTries = 3;
    internal static readonly TimeSpan SubscribeRetry = TimeSpan.FromSeconds(2);

    /// <summary>After Twitch couldn't be reached to subscribe a kind, it's tried again this much later.</summary>
    internal static readonly TimeSpan RetryLater = TimeSpan.FromSeconds(30);

    private readonly TwitchAccount _account;
    private readonly TwitchApi _api;
    private readonly TwitchEventSub _eventSub;
    private readonly ISoundKeys _keys;
    private readonly ISettingsService _settings;
    private readonly IStudioStateProvider _studio;
    private readonly IAlertQueue _queue;
    private readonly TimeProvider _time;
    private readonly ILogger<TwitchAlerts> _logger;
    private readonly object _gate = new();
    private readonly HashSet<AlertKind> _subscribed = [];
    private readonly HashSet<AlertKind> _pending = [];
    private readonly HashSet<AlertKind> _refused = [];

    // Kinds Twitch couldn't be reached for: they wait for the retry timer instead of being asked again at once.
    private readonly HashSet<AlertKind> _retrying = [];

    // The id Twitch gave each subscription made on this connection (none when it was already there), to take it back.
    private readonly Dictionary<AlertKind, string> _ids = [];

    // Kinds being taken back from Twitch right now, with the id being deleted: they aren't asked for again until that's done.
    private readonly Dictionary<AlertKind, string> _deleting = [];
    private readonly Queue<Func<Task>> _outbox = new();
    private AlertsStatus _status = AlertsStatus.Off;
    private EventSubConnection _connection = EventSubConnection.Off;
    private string? _sessionId;
    private CancellationToken _sessionToken;
    private string? _refusedAll;

    // The permissions and sign-in that _refused was filled under.
    private string? _refusedGrant;
    private ITimer? _retry;
    private int _run;
    private bool _listening;

    // A kind couldn't be taken back from Twitch, so the connection starts over with only the kinds that are on.
    private bool _restart;
    private bool _draining;
    private bool _started;
    private bool _disposed;
    private string? _soundRewardProblem;

    public TwitchAlerts(
        TwitchAccount account,
        TwitchApi api,
        TwitchEventSub eventSub,
        ISoundKeys keys,
        ISettingsService settings,
        IStudioStateProvider studio,
        IAlertQueue queue,
        TimeProvider time,
        ILogger<TwitchAlerts> logger)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(eventSub);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _account = account;
        _api = api;
        _eventSub = eventSub;
        _keys = keys;
        _settings = settings;
        _studio = studio;
        _queue = queue;
        _time = time;
        _logger = logger;
    }

    public AlertsStatus Status { get { lock (_gate) return _status; } }
    public string? SoundRewardProblem { get { lock (_gate) return _soundRewardProblem; } }

    public event EventHandler? Changed;

    /// <summary>Stream Studio started: from now on, it follows her alerts, her Twitch connection and whether she's live.</summary>
    internal void Start()
    {
        lock (_gate)
        {
            if (_disposed || _started) return;
            _started = true;
        }

        _account.Changed += OnSomethingChanged;
        _keys.Changed += OnSomethingChanged;
        _settings.Changed += OnSomethingChanged;
        _studio.Changed += OnStudioChanged;
        Reconcile();
    }

    /// <summary>Stream Studio is stopping: stops listening.</summary>
    internal async Task StopAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _run++;
            _listening = false;
            _retry?.Dispose();
            _retry = null;
        }

        _account.Changed -= OnSomethingChanged;
        _keys.Changed -= OnSomethingChanged;
        _settings.Changed -= OnSomethingChanged;
        _studio.Changed -= OnStudioChanged;
        await _eventSub.StopAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>What Twitch's docs say each event type's condition is: her own channel.</summary>
    internal static IReadOnlyDictionary<string, string> Condition(AlertKind kind, string userId) => kind switch
    {
        AlertKind.Follow => new Dictionary<string, string>(StringComparer.Ordinal) { ["broadcaster_user_id"] = userId, ["moderator_user_id"] = userId },
        AlertKind.Raid => new Dictionary<string, string>(StringComparer.Ordinal) { ["to_broadcaster_user_id"] = userId },
        _ => new Dictionary<string, string>(StringComparer.Ordinal) { ["broadcaster_user_id"] = userId },
    };

    private void OnStudioChanged(object? sender, StudioChangedEventArgs e)
    {
        if (e.Area is StudioAreas.Alerts or StudioAreas.All) OnSomethingChanged(sender, e);
    }

    private void OnSomethingChanged(object? sender, EventArgs e)
    {
        try
        {
            Reconcile();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't update whether alerts listen to Twitch.");
        }
    }

    /// <summary>
    /// Starts or stops listening, subscribes newly turned-on kinds and takes turned-off kinds back from Twitch, to match
    /// where everything is now.
    /// </summary>
    private void Reconcile()
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            var plan = PlanLocked();
            ForgetOldRefusalsLocked(plan);
            if (plan.Listen && DropTurnedOffLocked(plan))
            {
                RefusedAllLocked();
                plan = PlanLocked();
            }

            if (_listening && (!plan.Listen || _restart))
            {
                _listening = false;
                _run++;
                ForgetSessionLocked();
                _refused.Clear();
                _connection = EventSubConnection.Off;
                _outbox.Enqueue(_eventSub.StopAsync);
            }

            if (plan.Listen && !_listening)
            {
                _listening = true;
                var run = ++_run;
                var listener = new Listener(this, run);
                _connection = EventSubConnection.Connecting;
                _outbox.Enqueue(() =>
                {
                    lock (_gate)
                    {
                        if (_disposed || run != _run) return Task.CompletedTask;
                    }

                    _eventSub.Start(listener);
                    return Task.CompletedTask;
                });
            }

            if (plan.Listen && _sessionId is { } sessionId)
            {
                var more = plan.Kinds.Where(kind => !_subscribed.Contains(kind) && !_pending.Contains(kind) && !_refused.Contains(kind) && !_retrying.Contains(kind) && !_deleting.ContainsKey(kind)).ToArray();
                if (more.Length > 0)
                {
                    _pending.UnionWith(more);
                    var run = _run;
                    var grant = GrantLocked();
                    var token = _sessionToken;
                    Task.Run(() => SubscribeKindsAsync(run, sessionId, grant, more, token), CancellationToken.None).FireAndLog(_logger, "SubscribeKindsAsync");
                }
            }

            changed = SetLocked(StatusLocked(plan));
        }

        Drain();
        if (changed) RaiseChanged();
    }

    private sealed record Plan(bool Listen, AlertsListening Before, IReadOnlyList<AlertKind> Kinds, IReadOnlyList<string> Missing, string Key);

    // Under _gate.
    private Plan PlanLocked()
    {
        var alerts = _studio.Current.Alerts;
        var on = alerts is { Enabled: true }
            ? AlertCatalog.All.Where(info => alerts.Rule(info.Kind) is { Enabled: true }
                || (info.Kind == AlertKind.Redemption && alerts.SoundRewardsEnabled && alerts.SoundRewards.Count > 0)).Select(static info => info.Kind).ToArray()
            : [];
        if (!_started || on.Length == 0) return new Plan(false, AlertsListening.Off, [], [], string.Empty);
        if (_account.Status.Connection != ChannelConnection.Connected) return new Plan(false, AlertsListening.NotConnected, [], [], string.Empty);
        var granted = _account.Scopes;
        if (granted is null) return new Plan(false, AlertsListening.Checking, [], [], string.Empty);

        var needed = AlertCatalog.ScopesNeeded(alerts).ToList();
        if (alerts is { SoundRewardsEnabled: true, SoundRewards.Count: > 0 } && !needed.Contains(TwitchScopes.Redemptions))
            needed.Add(TwitchScopes.Redemptions);
        var missing = needed.Where(scope => !granted.Contains(scope) && !(scope == TwitchScopes.Redemptions && granted.Contains(TwitchScopes.ManageRedemptions))).ToArray();
        var allowed = AlertCatalog.Allowed(granted);
        var kinds = on.Where(kind => allowed.Contains(kind) || kind == AlertKind.Redemption && granted.Contains(TwitchScopes.ManageRedemptions)).ToArray();
        if (kinds.Length == 0) return new Plan(false, AlertsListening.NeedsApproval, [], missing, string.Empty);

        var keys = _keys.State;
        var live = (keys.Live || keys.InGrace) && TwitchTurnedOn();
        if (!alerts!.ListenWhenNotLive && !live) return new Plan(false, AlertsListening.WaitingForLive, kinds, missing, string.Empty);

        // A new sign-in (connecting again, or approving more) is a fresh start, even with the same permissions.
        var key = string.Join(",", kinds) + "|" + GrantLocked();
        if (string.Equals(key, _refusedAll, StringComparison.Ordinal)) return new Plan(false, AlertsListening.Refused, kinds, missing, key);
        return new Plan(true, AlertsListening.Listening, kinds, missing, key);
    }

    // Under _gate: the permissions she approved and how many times she has signed in. A new sign-in changes it even when
    // the permissions are the same, and approving more changes it too.
    private string GrantLocked()
    {
        var scopes = _account.Scopes is { } granted ? string.Join(" ", granted.Order(StringComparer.Ordinal)) : string.Empty;
        return scopes + "|" + _account.SignIns.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // Under _gate: what Twitch refused only counts under the permissions and sign-in it refused under, and only while that kind
    // is on. After she approves again, or turns the kind off and on, the kind is asked once more; a refusal is remembered under
    // what she has now, so Stream Studio doesn't ask again and again.
    private void ForgetOldRefusalsLocked(Plan plan)
    {
        var grant = GrantLocked();
        if (!string.Equals(grant, _refusedGrant, StringComparison.Ordinal))
        {
            _refusedGrant = grant;
            _refused.Clear();
        }

        _refused.RemoveWhere(kind => !plan.Kinds.Contains(kind));
    }

    // Under _gate: takes back the subscription of every kind that is no longer on (or no longer approved), so Twitch stops
    // sending it now and not when the connection closes. A kind whose id isn't known, or that couldn't be taken back, starts
    // the connection over with only what is on. Returns whether a kind was dropped.
    private bool DropTurnedOffLocked(Plan plan)
    {
        var dropped = false;
        foreach (var kind in _subscribed.Where(kind => !plan.Kinds.Contains(kind)).ToArray())
        {
            _subscribed.Remove(kind);
            dropped = true;
            if (_ids.Remove(kind, out var id))
            {
                _deleting[kind] = id;
                var run = _run;
                var token = _sessionToken;
                Task.Run(() => DeleteKindAsync(run, kind, id, token), CancellationToken.None).FireAndLog(_logger, "DeleteKindAsync");
            }
            else
            {
                _restart = true;
            }
        }

        return dropped;
    }

    // Under _gate.
    private AlertsStatus StatusLocked(Plan plan)
    {
        var listening = plan.Listen
            ? _connection switch
            {
                EventSubConnection.Connected when _subscribed.Count > 0 => AlertsListening.Listening,
                EventSubConnection.Reconnecting => AlertsListening.Reconnecting,
                _ => AlertsListening.Connecting,
            }
            : plan.Before;
        var refused = plan.Kinds.Where(kind => _refused.Contains(kind) || (plan.Before == AlertsListening.Refused)).ToArray();
        return new AlertsStatus(listening, plan.Missing, refused);
    }

    // Under _gate.
    private bool SetLocked(AlertsStatus status)
    {
        if (_status.Same(status)) return false;
        _status = status;
        return true;
    }

    // Under _gate.
    private void ForgetSessionLocked()
    {
        _sessionId = null;
        _sessionToken = CancellationToken.None;
        _subscribed.Clear();
        _pending.Clear();
        _retrying.Clear();
        _ids.Clear();
        _deleting.Clear();
        _restart = false;
    }

    private bool TwitchTurnedOn() =>
        _settings.Current.Destinations?.Any(static d => d.Enabled && string.Equals(d.Id, DestinationSettings.TwitchId, StringComparison.Ordinal)) == true;

    private async Task SubscribeSessionAsync(int run, string sessionId, CancellationToken cancellationToken)
    {
        AlertKind[] kinds;
        string grant;
        lock (_gate)
        {
            if (run != _run || !_listening) return;
            ForgetSessionLocked();
            _refused.Clear();
            grant = GrantLocked();
            _refusedGrant = grant;
            _sessionId = sessionId;
            _sessionToken = cancellationToken;
            kinds = [.. PlanLocked().Kinds];
            _pending.UnionWith(kinds);
        }

        await SubscribeKindsAsync(run, sessionId, grant, kinds, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="grant">The permissions and sign-in she had when these kinds were asked for.</param>
    private async Task SubscribeKindsAsync(int run, string sessionId, string grant, IReadOnlyList<AlertKind> kinds, CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(kinds.Select(kind => SubscribeOneAsync(sessionId, kind, cancellationToken))).ConfigureAwait(false);
        var retry = false;
        lock (_gate)
        {
            if (run != _run || !string.Equals(_sessionId, sessionId, StringComparison.Ordinal)) return;
            var current = GrantLocked();
            for (var i = 0; i < kinds.Count; i++)
            {
                _pending.Remove(kinds[i]);
                switch (results[i].Outcome)
                {
                    case Outcome.Subscribed:
                        _subscribed.Add(kinds[i]);
                        if (results[i].Id is { } id) _ids[kinds[i]] = id;
                        else _ids.Remove(kinds[i]);
                        break;
                    case Outcome.Refused:
                        // Twitch refused under permissions she has changed since: the kind is asked again below.
                        if (string.Equals(grant, current, StringComparison.Ordinal)) _refused.Add(kinds[i]);
                        break;
                    case Outcome.TryLater:
                        _retrying.Add(kinds[i]);
                        retry = true;
                        break;
                }
            }

            RefusedAllLocked();
            if (retry && _retry is null && !_disposed)
            {
                _retry = _time.CreateTimer(static state => ((TwitchAlerts)state!).RetryNow(), this, RetryLater, Timeout.InfiniteTimeSpan);
            }
        }

        Reconcile();
    }

    // Under _gate: when Twitch refused every kind, it stops until her alerts or her permissions change, instead of
    // connecting again and again (an unused connection is closed by Twitch after 10 seconds).
    private void RefusedAllLocked()
    {
        if (_subscribed.Count > 0 || _pending.Count > 0 || _refused.Count == 0) return;
        var plan = PlanLocked();
        if (plan.Listen && plan.Kinds.All(_refused.Contains))
        {
            _refusedAll = plan.Key;
            _logger.LogInformation("Twitch alerts: Twitch refused every kind of alert, so Stream Studio stopped listening until your alerts or permissions change.");
        }
    }

    private void RetryNow()
    {
        lock (_gate)
        {
            _retry?.Dispose();
            _retry = null;
            _retrying.Clear();
        }

        OnSomethingChanged(this, EventArgs.Empty);
    }

    private enum Outcome
    {
        Subscribed,
        Refused,
        TryLater,
        Stopped,
    }

    /// <param name="Id">Twitch's id for the new subscription (none when it already existed).</param>
    private readonly record struct Subscribing(Outcome Outcome, string? Id = null);

    private async Task<Subscribing> SubscribeOneAsync(string sessionId, AlertKind kind, CancellationToken cancellationToken)
    {
        var info = AlertCatalog.Of(kind);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var reply = await _account.CallAsync(
                    (session, ct) => _api.SubscribeEventAsync(session, sessionId, info.EventType, info.EventVersion, Condition(kind, session.UserId), ct),
                    cancellationToken).ConfigureAwait(false);
                if (reply.Ok || reply.Status == 409)
                {
                    if (reply.Value is { } subscription)
                    {
                        _logger.LogDebug(
                            "Twitch alerts: {Type} subscribed ({Status}, cost {Cost}, {Total} of {Max}).",
                            info.EventType, subscription.Status, subscription.Cost, subscription.TotalCost, subscription.MaxTotalCost);
                    }

                    return new Subscribing(Outcome.Subscribed, reply.Value?.Id);
                }

                switch (reply.Kind)
                {
                    case TwitchReplyKind.NotConnected or TwitchReplyKind.SignInLost:
                        return new Subscribing(Outcome.Stopped);
                    case TwitchReplyKind.BadRequest or TwitchReplyKind.Unauthorized or TwitchReplyKind.Forbidden or TwitchReplyKind.NotFound or TwitchReplyKind.Unexpected:
                        _logger.LogInformation("Twitch alerts: Twitch didn't allow {Kind} alerts (it answered {Status}).", kind, reply.Status);
                        return new Subscribing(Outcome.Refused);
                }

                if (attempt >= SubscribeTries)
                {
                    _logger.LogInformation("Twitch alerts: couldn't reach Twitch for {Kind} alerts ({Reply}); trying again soon.", kind, reply.Kind);
                    return new Subscribing(Outcome.TryLater);
                }

                var wait = reply.Kind == TwitchReplyKind.RateLimited
                    ? TwitchWaits.UntilReset(reply.RateLimit, _time.GetUtcNow(), SubscribeRetry, RetryLater)
                    : TimeSpan.FromTicks(SubscribeRetry.Ticks * attempt);
                await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new Subscribing(Outcome.Stopped);
        }
    }

    /// <summary>
    /// Takes a turned-off kind's subscription back from Twitch. When Twitch can't be made to (or it's the connection that
    /// ends), the connection starts over with only the kinds that are on, so Twitch stops sending it anyway.
    /// </summary>
    private async Task DeleteKindAsync(int run, AlertKind kind, string id, CancellationToken cancellationToken)
    {
        var outcome = await DeleteOneAsync(kind, id, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            if (run != _run || !_deleting.TryGetValue(kind, out var current) || !string.Equals(current, id, StringComparison.Ordinal)) return;
            if (outcome == Removal.Stopped) return;
            _deleting.Remove(kind);
            if (outcome == Removal.Failed) _restart = true;
        }

        Reconcile();
    }

    private enum Removal
    {
        Done,
        Failed,
        Stopped,
    }

    private async Task<Removal> DeleteOneAsync(AlertKind kind, string id, CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var reply = await _account.CallAsync((session, ct) => _api.DeleteEventSubscriptionAsync(session, id, ct), cancellationToken).ConfigureAwait(false);

                // Twitch says it's not there: it's gone already.
                if (reply.Ok || reply.Kind == TwitchReplyKind.NotFound) return Removal.Done;
                switch (reply.Kind)
                {
                    case TwitchReplyKind.NotConnected or TwitchReplyKind.SignInLost:
                        return Removal.Stopped;
                    case TwitchReplyKind.BadRequest or TwitchReplyKind.Unauthorized or TwitchReplyKind.Forbidden or TwitchReplyKind.Unexpected:
                        _logger.LogInformation("Twitch alerts: Twitch didn't take {Kind} alerts back (it answered {Status}).", kind, reply.Status);
                        return Removal.Failed;
                }

                if (attempt >= SubscribeTries)
                {
                    _logger.LogInformation("Twitch alerts: couldn't reach Twitch to take {Kind} alerts back ({Reply}).", kind, reply.Kind);
                    return Removal.Failed;
                }

                var wait = reply.Kind == TwitchReplyKind.RateLimited
                    ? TwitchWaits.UntilReset(reply.RateLimit, _time.GetUtcNow(), SubscribeRetry, RetryLater)
                    : TimeSpan.FromTicks(SubscribeRetry.Ticks * attempt);
                await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Removal.Stopped;
        }
    }

    private void Moved(int run, string sessionId)
    {
        lock (_gate)
        {
            if (run != _run || !_listening) return;
            _sessionId = sessionId;
        }
    }

    private void Notification(int run, string subscriptionType, JsonElement evt)
    {
        lock (_gate)
        {
            if (run != _run || !_listening) return;
        }

        if (TwitchEventSubParser.ToAlert(subscriptionType, evt) is not { } alert) return;
        if (alert.Kind == AlertKind.Redemption && alert.RewardId is { } rewardId && _account.Session is { } session
            && _studio.Current.Alerts is { } settings)
        {
            var fingerprint = TwitchSoundRewards.Fingerprint(session.ClientId);
            var reward = settings.SoundRewards.FirstOrDefault(r => r is not null && r.BroadcasterId == session.UserId
                && r.ClientIdFingerprint == fingerprint && r.RewardId == rewardId);
            if (reward is not null)
            {
                if (!settings.SoundRewardsEnabled)
                {
                    SetSoundRewardProblem("Sound rewards are off. Review or refund the redemption on Twitch.");
                    return;
                }
                var rewardResult = _queue.AddSoundReward(alert, reward, success =>
                {
                    if (success && alert.RedemptionId is { } redemptionId)
                        _ = FulfillRewardAsync(session.UserId, fingerprint, rewardId, redemptionId);
                    else
                    {
                        _logger.LogWarning("A sound reward did not finish playing; its redemption remains pending on Twitch.");
                        SetSoundRewardProblem("A sound reward didn't finish playing. Review or refund it on Twitch.");
                    }
                });
                if (rewardResult != AlertAddResult.Queued)
                {
                    _logger.LogWarning("A sound reward could not be queued ({Result}); its redemption remains pending on Twitch.", rewardResult);
                    SetSoundRewardProblem("A sound reward couldn't play. Review or refund it on Twitch.");
                }
                return;
            }
        }
        var result = _queue.Add(alert);
        _logger.LogDebug("Twitch alerts: a {Kind} event came in ({Result}).", alert.Kind, result);
    }

    private async Task FulfillRewardAsync(string broadcasterId, string fingerprint, string rewardId, string redemptionId)
    {
        var reply = await _account.CallAsync((session, ct) =>
            session.UserId == broadcasterId && TwitchSoundRewards.Fingerprint(session.ClientId) == fingerprint
                ? _api.FulfillRedemptionAsync(session, rewardId, redemptionId, ct)
                : Task.FromResult(TwitchReply<TwitchDone>.Of(TwitchReplyKind.NotConnected)), CancellationToken.None).ConfigureAwait(false);
        if (!reply.Ok)
        {
            _logger.LogWarning("Twitch could not mark a played sound reward fulfilled ({Kind}); review it on Twitch.", reply.Kind);
            SetSoundRewardProblem("A sound played, but Twitch didn't confirm it was fulfilled. Review it on Twitch.");
        }
    }

    private void SetSoundRewardProblem(string problem)
    {
        lock (_gate) _soundRewardProblem = problem;
        RaiseChanged();
    }

    private void Revoked(int run, string subscriptionType)
    {
        lock (_gate)
        {
            if (run != _run || AlertCatalog.ForEvent(subscriptionType) is not { } info) return;
            _subscribed.Remove(info.Kind);
            _ids.Remove(info.Kind);
            _refused.Add(info.Kind);
            RefusedAllLocked();
        }

        Reconcile();
    }

    private void ConnectionChanged(int run, EventSubConnection connection)
    {
        lock (_gate)
        {
            if (run != _run || !_listening) return;
            _connection = connection;
            if (connection != EventSubConnection.Connected) ForgetSessionLocked();
        }

        Reconcile();
    }

    /// <summary>Starts and stops the connection in the order they were decided, one at a time.</summary>
    private void Drain()
    {
        lock (_gate)
        {
            if (_draining) return;
            _draining = true;
        }

        _ = Task.Run(async () =>
        {
            while (true)
            {
                Func<Task> next;
                lock (_gate)
                {
                    if (_outbox.Count == 0)
                    {
                        _draining = false;
                        return;
                    }

                    next = _outbox.Dequeue();
                }

                try
                {
                    await next().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Twitch alerts: couldn't start or stop listening.");
                }
            }
        });
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Something that shows the alerts' state couldn't update.");
        }
    }

    /// <summary>One run of the connection: what it says is ignored once a newer run has started.</summary>
    private sealed class Listener(TwitchAlerts owner, int run) : IEventSubListener
    {
        public Task SubscribeAsync(string sessionId, CancellationToken cancellationToken) => owner.SubscribeSessionAsync(run, sessionId, cancellationToken);

        public void Moved(string sessionId) => owner.Moved(run, sessionId);

        public void Notification(string subscriptionType, JsonElement evt) => owner.Notification(run, subscriptionType, evt);

        public void Revoked(string subscriptionType, string? because) => owner.Revoked(run, subscriptionType);

        public void ConnectionChanged(EventSubConnection connection) => owner.ConnectionChanged(run, connection);
    }
}
