using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Hotkeys;

/// <summary>
/// Whether her sounds' keys are on (0.10.0): while she's live, for a minute after the stream stops (so a short
/// reconnect doesn't switch them off), and while she's testing them. The rest of the time they're let go of, so her game
/// and other apps get those keys.
/// </summary>
/// <param name="Live">She's live: the stream is going out (<see cref="ObsStatus.Streaming"/>), or the relay is live.</param>
/// <param name="GraceEndsAt">The stream just stopped: the keys stay on until then, in case it's only reconnecting.</param>
/// <param name="TestEndsAt">She's testing her keys until then. Only she starts a test; it's never saved.</param>
public sealed record SoundKeysState(bool Live, DateTimeOffset? GraceEndsAt, DateTimeOffset? TestEndsAt)
{
    public static SoundKeysState Off { get; } = new(false, null, null);

    public bool Testing => TestEndsAt is not null;

    public bool InGrace => GraceEndsAt is not null;

    /// <summary>Her sounds' keys are registered.</summary>
    public bool On => Live || InGrace || Testing;
}

/// <summary>
/// Turns her sounds' keys on while she's live, or while she's testing them (see <see cref="SoundKeysState"/>).
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when <see cref="State"/> changes.
/// </summary>
public interface ISoundKeys : INotifyChanged
{
    SoundKeysState State { get; }

    /// <summary>
    /// She turned on "Test keys": her sounds' keys work for <see cref="SoundKeys.TestLength"/> (or until she stops it),
    /// even though she isn't live. Starting it again starts the time again. Nothing happens while she's live.
    /// </summary>
    void StartTest();

    /// <summary>She stopped the test. Nothing happens when there isn't one.</summary>
    void StopTest();
}

/// <summary>
/// Watches whether she's live, and keeps her test going for its time. Live uses the same test as the go-live shortcut:
/// the stream is going out, or the relay is live. Nothing here is saved, so a test is always off when Stream Studio starts.
/// </summary>
public sealed class SoundKeys : ISoundKeys, IDisposable
{
    /// <summary>How long a test lasts.</summary>
    public static readonly TimeSpan TestLength = TimeSpan.FromMinutes(10);

    /// <summary>How long the keys stay on after the stream stops, in case it's only reconnecting.</summary>
    public static readonly TimeSpan ReconnectGrace = TimeSpan.FromMinutes(1);

    private readonly IObsController _obs;
    private readonly IRelayEngine _relay;
    private readonly TimeProvider _time;
    private readonly ILogger<SoundKeys> _logger;
    private readonly object _gate = new();
    private SoundKeysState _state = SoundKeysState.Off;
    private ITimer? _graceTimer;
    private ITimer? _testTimer;
    private int _graceRound;
    private int _testRound;
    private bool _disposed;

    public SoundKeys(IObsController obs, IRelayEngine relay, TimeProvider time, ILogger<SoundKeys> logger)
    {
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(relay);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _obs = obs;
        _relay = relay;
        _time = time;
        _logger = logger;
        obs.StatusChanged += OnStreamChanged;
        relay.StatusChanged += OnStreamChanged;
        Follow();
    }

    public SoundKeysState State { get { lock (_gate) return _state; } }

    public event EventHandler? Changed;

    public void StartTest()
    {
        lock (_gate)
        {
            if (_disposed || _state.Live) return;
            StopTimer(ref _testTimer);
            var round = ++_testRound;
            _state = _state with { TestEndsAt = _time.GetUtcNow() + TestLength };
            _testTimer = _time.CreateTimer(OnTestOver, round, TestLength, Timeout.InfiniteTimeSpan);
        }

        _logger.LogInformation("Sound keys: test started.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void StopTest()
    {
        lock (_gate)
        {
            if (_disposed || !_state.Testing) return;
            EndTest();
        }

        _logger.LogInformation("Sound keys: test stopped.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnStreamChanged(object? sender, EventArgs e)
    {
        try
        {
            Follow();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't check whether the stream is live for sound keys");
        }
    }

    private void Follow()
    {
        string what;
        lock (_gate)
        {
            // Read under the lock: when the engine and the relay change at once (as she stops), the last event to get here
            // sees the newest status, so an older read can't leave her keys on. Neither raises its event under its own lock.
            var live = _obs.Status.Streaming || _relay.Status.Phase == RelayPhase.Live;
            if (_disposed || live == _state.Live) return;
            if (live)
            {
                // Live: the keys are on for as long as the stream is, so a test or a reconnect wait isn't needed.
                StopTimer(ref _graceTimer);
                _graceRound++;
                if (_state.Testing) EndTest();
                _state = new SoundKeysState(true, null, null);
                what = "on (live)";
            }
            else
            {
                StopTimer(ref _graceTimer);
                var round = ++_graceRound;
                _state = _state with { Live = false, GraceEndsAt = _time.GetUtcNow() + ReconnectGrace };
                _graceTimer = _time.CreateTimer(OnGraceOver, round, ReconnectGrace, Timeout.InfiniteTimeSpan);
                what = "staying on for a minute (the stream stopped)";
            }
        }

        _logger.LogInformation("Sound keys {State}.", what);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Each timer only ends the wait it was started for: an older one that fires late does nothing.
    private void OnGraceOver(object? round)
    {
        lock (_gate)
        {
            if (_disposed || round is not int r || r != _graceRound || !_state.InGrace) return;
            StopTimer(ref _graceTimer);
            _state = _state with { GraceEndsAt = null };
        }

        _logger.LogInformation("Sound keys: the stream didn't come back, so they're off unless you're testing.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnTestOver(object? round)
    {
        lock (_gate)
        {
            if (_disposed || round is not int r || r != _testRound || !_state.Testing) return;
            EndTest();
        }

        _logger.LogInformation("Sound keys: test ended after its time.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Under the lock.
    private void EndTest()
    {
        StopTimer(ref _testTimer);
        _testRound++;
        _state = _state with { TestEndsAt = null };
    }

    private static void StopTimer(ref ITimer? timer)
    {
        timer?.Dispose();
        timer = null;
    }

    public void Dispose()
    {
        _obs.StatusChanged -= OnStreamChanged;
        _relay.StatusChanged -= OnStreamChanged;
        lock (_gate)
        {
            _disposed = true;
            StopTimer(ref _graceTimer);
            StopTimer(ref _testTimer);
            _state = SoundKeysState.Off;
        }
    }
}
