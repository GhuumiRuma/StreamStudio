using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>
/// Her Twitch channel for the pages (0.11.0): her viewer count while she's live, and her stream title.
/// <para>
/// "Live" is the sound keys' test (<see cref="ISoundKeys"/>): the stream is going out or the relay is live, plus the minute
/// after a stop in case it's reconnecting. A key test isn't a stream, so it never counts. While she's live with Twitch
/// turned on and connected, it asks Twitch for her stream about once a minute (Twitch updates the number about that
/// often), and backs off when Twitch can't answer or asks it to wait. The rest of the time it asks nothing.
/// </para>
/// </summary>
internal sealed class TwitchChannel : IChannelPlatform, IDisposable
{
    internal static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(60);

    /// <summary>Twitch can take a minute to list a new stream, so it asks a bit sooner until it does.</summary>
    internal static readonly TimeSpan PollWhileStarting = TimeSpan.FromSeconds(30);

    /// <summary>How long after she goes live a stream Twitch doesn't list yet counts as "starting".</summary>
    internal static readonly TimeSpan StartingFor = TimeSpan.FromMinutes(5);

    /// <summary>The longest wait between two asks, after problems or when Twitch asks to wait.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(5);

    /// <summary>After this many asks in a row without an answer, the count says it's unavailable.</summary>
    internal const int FailuresBeforeUnavailable = 3;

    /// <summary>The wait after asks in a row without an answer: <see cref="PollEvery"/>, doubling each time, at most <see cref="MaxWait"/>.</summary>
    private static readonly BackoffSchedule FailedWaits = new(new[] { 1, 2, 4, 8 }.Select(times => PollEvery * times > MaxWait ? MaxWait : PollEvery * times));

    private const int MaxDetailLength = 150;

    private readonly TwitchAccount _account;
    private readonly TwitchApi _api;
    private readonly ISoundKeys _soundKeys;
    private readonly ISettingsService _settings;
    private readonly ISecretMasker _masker;
    private readonly TimeProvider _time;
    private readonly ILogger<TwitchChannel> _logger;
    private readonly object _gate = new();
    private ChannelStatus _status;
    private CancellationTokenSource? _poll;
    private int _pollRound;
    private bool _wasLive;
    private DateTimeOffset? _liveSince;
    private bool _started;
    private bool _disposed;

    public TwitchChannel(
        TwitchAccount account,
        TwitchApi api,
        ISoundKeys soundKeys,
        ISettingsService settings,
        ISecretMasker masker,
        TimeProvider time,
        ILogger<TwitchChannel> logger)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(soundKeys);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(masker);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _account = account;
        _api = api;
        _soundKeys = soundKeys;
        _settings = settings;
        _masker = masker;
        _time = time;
        _logger = logger;
        var status = account.Status;
        _status = new ChannelStatus(status.Connection, status.Login, ViewerCount.None);
        account.Changed += OnSomethingChanged;
        soundKeys.Changed += OnSomethingChanged;
        settings.Changed += OnSomethingChanged;
    }

    public string DestinationId => DestinationSettings.TwitchId;

    public string Name => "Twitch";

    public string ConnectRoute => "/twitch";

    public int TitleMaxLength => TitleText.TwitchMaxLength;

    public ChannelStatus Status { get { lock (_gate) return _status; } }

    public event EventHandler? Changed;

    /// <summary>Stream Studio started: from now on, it follows whether she's live.</summary>
    internal void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _started = true;
        }

        Reconcile();
    }

    /// <summary>Stream Studio is stopping: stops asking.</summary>
    internal void Stop()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopPollLocked();
        }

        _account.Changed -= OnSomethingChanged;
        _soundKeys.Changed -= OnSomethingChanged;
        _settings.Changed -= OnSomethingChanged;
    }

    public void Dispose() => Stop();

    public async Task<TitleResult> ReadTitleAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _account.CallAsync(_api.GetChannelAsync, cancellationToken).ConfigureAwait(false);
        return reply.Ok ? new TitleResult(reply.Value!.Title) : Problem(reply);
    }

    public async Task<TitleResult> UpdateTitleAsync(string title, CancellationToken cancellationToken = default)
    {
        var clean = TitleText.Clean(title);
        if (clean.Length == 0) return TitleResult.Failed(TitleProblem.Empty);
        if (clean.Length > TitleMaxLength) return TitleResult.Failed(TitleProblem.TooLong);

        var reply = await _account.CallAsync((session, ct) => _api.UpdateTitleAsync(session, clean, ct), cancellationToken).ConfigureAwait(false);
        if (!reply.Ok)
        {
            _logger.LogInformation("Twitch didn't change the stream title ({Kind}).", reply.Kind);
            return Problem(reply);
        }

        _logger.LogInformation("Stream title changed on Twitch ({Length} characters).", clean.Length);

        // Read it back, so the page shows what Twitch has. Twitch can take a moment to show the new one: then it's the
        // title that was sent, which Twitch accepted.
        var back = await _account.CallAsync(_api.GetChannelAsync, cancellationToken).ConfigureAwait(false);
        return new TitleResult(back.Ok && string.Equals(back.Value!.Title, clean, StringComparison.Ordinal) ? back.Value.Title : clean);
    }

    private TitleResult Problem<T>(TwitchReply<T> reply)
        where T : class => reply.Kind switch
        {
            TwitchReplyKind.NotConnected => TitleResult.Failed(TitleProblem.NotConnected),
            TwitchReplyKind.SignInLost => TitleResult.Failed(TitleProblem.SignInExpired),
            TwitchReplyKind.Offline => TitleResult.Failed(TitleProblem.NoInternet),
            TwitchReplyKind.RateLimited or TwitchReplyKind.ServerError => TitleResult.Failed(TitleProblem.Busy),
            _ => TitleResult.Failed(TitleProblem.Refused, Detail(reply.Message ?? reply.Error)),
        };

    /// <summary>What Twitch said, as one short line of plain text with anything secret masked.</summary>
    private string? Detail(string? words)
    {
        if (string.IsNullOrWhiteSpace(words)) return null;
        var clean = TitleText.Clean(_masker.Mask(words));
        if (clean.Length == 0) return null;
        return clean.Length <= MaxDetailLength ? clean : clean[..MaxDetailLength].TrimEnd() + "…";
    }

    private void OnSomethingChanged(object? sender, EventArgs e)
    {
        try
        {
            Reconcile();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't update the Twitch viewer count's state.");
        }
    }

    /// <summary>Starts or stops asking for her viewer count to match whether she's live, connected and streaming to Twitch.</summary>
    private void Reconcile()
    {
        CancellationToken? start = null;
        var round = 0;
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            var account = _account.Status;
            var keys = _soundKeys.State;
            var now = _time.GetUtcNow();
            if (keys.Live && !_wasLive) _liveSince = now;
            _wasLive = keys.Live;
            if (!keys.Live && !keys.InGrace) _liveSince = null;

            var poll = _started
                && account.Connection == ChannelConnection.Connected
                && (keys.Live || keys.InGrace)
                && TwitchTurnedOn();
            var viewers = _status.Viewers;
            if (poll && _poll is null)
            {
                _poll = new CancellationTokenSource();
                round = ++_pollRound;
                start = _poll.Token;
                viewers = keys.Live && Starting(now) ? ViewerCount.Starting : ViewerCount.None;
            }
            else if (!poll)
            {
                StopPollLocked();
                viewers = ViewerCount.None;
            }

            changed = SetLocked(new ChannelStatus(account.Connection, account.Login, viewers));
        }

        if (start is { } token)
        {
            _logger.LogInformation("Twitch viewer count: asking Twitch about once a minute while you're live.");
            Task.Run(() => PollAsync(round, token)).FireAndLog(_logger, "PollAsync");
        }

        if (changed) RaiseChanged();
    }

    // Under _gate.
    private void StopPollLocked()
    {
        if (_poll is null) return;
        _poll.Cancel();
        _poll = null;
        _pollRound++;
    }

    private bool TwitchTurnedOn() =>
        _settings.Current.Destinations?.Any(static d => d.Enabled && string.Equals(d.Id, DestinationSettings.TwitchId, StringComparison.Ordinal)) == true;

    // Under _gate.
    private bool Starting(DateTimeOffset now) => _liveSince is { } since && now - since < StartingFor;

    private async Task PollAsync(int round, CancellationToken cancellationToken)
    {
        var failures = 0;
        try
        {
            // Settles only to stop: when asking is cancelled, or her sign-in is gone (the account's change stops this).
            await TwitchRetry.UntilSettledAsync<bool>(async _ =>
            {
                if (cancellationToken.IsCancellationRequested) return true;
                var reply = await _account.CallAsync(_api.GetStreamAsync, cancellationToken).ConfigureAwait(false);
                TimeSpan wait;
                if (reply.Ok)
                {
                    failures = 0;
                    var shown = Show(round, reply.Value!);
                    wait = shown == ViewerCountKind.Starting ? PollWhileStarting : PollEvery;
                }
                else if (reply.Kind is TwitchReplyKind.NotConnected or TwitchReplyKind.SignInLost)
                {
                    return true;
                }
                else
                {
                    failures++;
                    if (failures >= FailuresBeforeUnavailable) Show(round, ViewerCount.Unavailable);
                    wait = FailedWaits.Delay(failures);
                }

                // Twitch's rate-limit headers: when it says to wait (429), or there's nothing left this minute, wait until it resets.
                if (reply.Kind == TwitchReplyKind.RateLimited || reply.RateLimit.Remaining == 0)
                {
                    var untilReset = TwitchWaits.UntilReset(reply.RateLimit, _time.GetUtcNow(), PollEvery, MaxWait);
                    if (untilReset > wait) wait = untilReset;
                }

                if (!reply.Ok)
                {
                    _logger.LogDebug("Twitch viewer count: no answer this time ({Kind}); asking again in {Seconds} s.", reply.Kind, (int)wait.TotalSeconds);
                }

                return TwitchRetry.After(wait);
            }, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The Twitch viewer count stopped because of an error.");
        }
    }

    /// <summary>Shows what Twitch said about her stream, if this is still the current round of asking.</summary>
    private ViewerCountKind Show(int round, TwitchStream stream)
    {
        ViewerCount viewers;
        bool changed;
        lock (_gate)
        {
            if (round != _pollRound || _poll is null) return ViewerCountKind.None;
            if (stream.Listed)
            {
                viewers = ViewerCount.Of(stream.Viewers);
            }
            else
            {
                // Not listed: just started (Twitch takes a minute), stopped (the reconnect minute), or not on Twitch.
                var keys = _soundKeys.State;
                viewers = !keys.Live ? ViewerCount.None
                    : Starting(_time.GetUtcNow()) ? ViewerCount.Starting
                    : ViewerCount.NotListed;
            }

            changed = SetLocked(_status with { Viewers = viewers });
        }

        if (changed) RaiseChanged();
        return viewers.Kind;
    }

    private void Show(int round, ViewerCount viewers)
    {
        bool changed;
        lock (_gate)
        {
            if (round != _pollRound || _poll is null) return;
            changed = SetLocked(_status with { Viewers = viewers });
        }

        if (changed) RaiseChanged();
    }

    // Under _gate.
    private bool SetLocked(ChannelStatus status)
    {
        if (_status == status) return false;
        _status = status;
        return true;
    }

    private void RaiseChanged() => SafeEvents.Raise(Changed, this, _logger, LogLevel.Debug, "Something that shows the Twitch viewer count couldn't update.");
}
