using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Hotkeys;

/// <summary>
/// 0.10.0: her sounds' keys are on while she's live (the stream is going out, or the relay is live), for a minute after
/// the stream stops in case it's only reconnecting, and while she's testing them. A test only starts when she starts it,
/// lasts ten minutes, and is never saved. The engine, the relay and the clock are fakes.
/// </summary>
public sealed class SoundKeysTests
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-10-23T19:30:00-07:00", CultureInfo.InvariantCulture));
    private readonly FakeEngine _engine = new();
    private readonly FakeRelay _relay = new();

    [Fact]
    public void The_times_are_the_ones_she_was_told_about()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), SoundKeys.TestLength);
        Assert.Equal(TimeSpan.FromMinutes(1), SoundKeys.ReconnectGrace);
    }

    [Fact]
    public void They_are_off_when_Stream_Studio_starts_and_she_isnt_live()
    {
        using var keys = NewKeys();

        Assert.Equal(SoundKeysState.Off, keys.State);
        Assert.False(keys.State.On);
        Assert.True(_engine.HasListeners);
        Assert.True(_relay.HasListeners);
    }

    [Fact]
    public void They_are_on_straight_away_when_Stream_Studio_starts_while_she_is_live()
    {
        _relay.Status = RelayStatus.Initial with { Phase = RelayPhase.Live };

        using var keys = NewKeys();

        Assert.Equal(new SoundKeysState(true, null, null), keys.State);
        Assert.True(keys.State.On);
    }

    [Fact]
    public void Going_live_turns_them_on_and_they_go_off_a_minute_after_the_stream_stops()
    {
        using var keys = NewKeys();
        var seen = Record(keys);

        _engine.SetStreaming(true);
        Assert.Equal(new SoundKeysState(true, null, null), keys.State);

        _engine.SetStreaming(false);
        Assert.False(keys.State.Live);
        Assert.True(keys.State.InGrace);
        Assert.True(keys.State.On);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(1), keys.State.GraceEndsAt);

        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.True(keys.State.On);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(SoundKeysState.Off, keys.State);
        Assert.Equal([true, true, false], seen.Select(s => s.On).ToArray());
    }

    [Fact]
    public void The_relay_going_live_counts_as_live_too()
    {
        using var keys = NewKeys();

        _relay.SetPhase(RelayPhase.Live);
        Assert.True(keys.State.Live);

        _relay.SetPhase(RelayPhase.WaitingForObs);
        Assert.False(keys.State.Live);
        Assert.True(keys.State.InGrace);

        _time.Advance(SoundKeys.ReconnectGrace);
        Assert.False(keys.State.On);
    }

    [Theory]
    [InlineData(RelayPhase.Stopped)]
    [InlineData(RelayPhase.Starting)]
    [InlineData(RelayPhase.WaitingForObs)]
    [InlineData(RelayPhase.Error)]
    public void Other_relay_phases_arent_live(RelayPhase phase)
    {
        using var keys = NewKeys();

        _relay.SetPhase(phase);

        Assert.Equal(SoundKeysState.Off, keys.State);
    }

    [Fact]
    public void A_short_reconnect_never_switches_them_off()
    {
        using var keys = NewKeys();
        var seen = Record(keys);
        _engine.SetStreaming(true);

        // The connection drops, and comes back 40 seconds later.
        _engine.SetStreaming(false);
        _time.Advance(TimeSpan.FromSeconds(40));
        Assert.True(keys.State.On);
        _engine.SetStreaming(true);

        // The first wait's end passes without switching them off.
        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(new SoundKeysState(true, null, null), keys.State);
        Assert.All(seen, s => Assert.True(s.On));
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public void Two_drops_in_a_row_each_get_their_own_minute()
    {
        using var keys = NewKeys();
        _engine.SetStreaming(true);
        _engine.SetStreaming(false);
        _time.Advance(TimeSpan.FromSeconds(50));
        _engine.SetStreaming(true);
        _engine.SetStreaming(false);

        // 70 seconds after the first drop, but only 20 after the second.
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.True(keys.State.InGrace);

        _time.Advance(TimeSpan.FromSeconds(40));
        Assert.False(keys.State.On);
    }

    [Fact]
    public void While_the_engine_or_the_relay_is_still_live_she_is_live()
    {
        using var keys = NewKeys();
        _engine.SetStreaming(true);
        _relay.SetPhase(RelayPhase.Live);
        var seen = Record(keys);

        _engine.SetStreaming(false);
        _engine.SetStreaming(false);
        Assert.True(keys.State.Live);
        Assert.Empty(seen);

        _relay.SetPhase(RelayPhase.WaitingForObs);
        Assert.True(keys.State.InGrace);
        Assert.Single(seen);
    }

    [Fact]
    public void Test_keys_turns_them_on_for_ten_minutes_then_they_stop_by_themselves()
    {
        using var keys = NewKeys();
        var seen = Record(keys);

        keys.StartTest();

        Assert.True(keys.State.Testing);
        Assert.True(keys.State.On);
        Assert.False(keys.State.Live);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(10), keys.State.TestEndsAt);

        _time.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1));
        Assert.True(keys.State.Testing);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(SoundKeysState.Off, keys.State);
        Assert.Equal([true, false], seen.Select(s => s.On).ToArray());
    }

    [Fact]
    public void Starting_the_test_again_starts_its_ten_minutes_again()
    {
        using var keys = NewKeys();
        keys.StartTest();
        _time.Advance(TimeSpan.FromMinutes(8));
        var seen = Record(keys);

        keys.StartTest();
        _time.Advance(TimeSpan.FromMinutes(8));

        Assert.True(keys.State.Testing);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(2), keys.State.TestEndsAt);
        Assert.Single(seen);

        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(keys.State.On);
    }

    [Fact]
    public void Stopping_the_test_turns_them_off_straight_away()
    {
        using var keys = NewKeys();
        var seen = Record(keys);
        keys.StartTest();

        keys.StopTest();
        Assert.Equal(SoundKeysState.Off, keys.State);

        // Nothing left to stop, and the test's old timer does nothing.
        keys.StopTest();
        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(SoundKeysState.Off, keys.State);
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void Going_live_ends_the_test_and_they_stay_on_for_the_whole_stream()
    {
        using var keys = NewKeys();
        keys.StartTest();

        _engine.SetStreaming(true);
        Assert.Equal(new SoundKeysState(true, null, null), keys.State);

        // Long past the test's ten minutes.
        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal(new SoundKeysState(true, null, null), keys.State);
    }

    [Fact]
    public void Test_keys_does_nothing_while_she_is_live()
    {
        using var keys = NewKeys();
        _engine.SetStreaming(true);
        var seen = Record(keys);

        keys.StartTest();
        keys.StopTest();

        Assert.Equal(new SoundKeysState(true, null, null), keys.State);
        Assert.Empty(seen);
    }

    [Fact]
    public void A_test_started_just_after_the_stream_stops_outlasts_the_reconnect_minute()
    {
        using var keys = NewKeys();
        _engine.SetStreaming(true);
        _engine.SetStreaming(false);

        keys.StartTest();
        _time.Advance(SoundKeys.ReconnectGrace);

        Assert.False(keys.State.InGrace);
        Assert.True(keys.State.Testing);
        Assert.True(keys.State.On);

        _time.Advance(SoundKeys.TestLength);
        Assert.Equal(SoundKeysState.Off, keys.State);
    }

    [Fact]
    public void A_test_never_carries_over_to_the_next_start()
    {
        using (var first = NewKeys())
        {
            first.StartTest();
            Assert.True(first.State.Testing);
        }

        using var next = NewKeys();

        Assert.Equal(SoundKeysState.Off, next.State);

        // Nothing about it can be saved: the pop-out's saved settings are whether it's open, its board and its spot.
        Assert.Equal(["BoardId", "Open", "Placement"], typeof(SoundboardWindowSettings).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(typeof(SoundKeys).GetConstructors().Single().GetParameters(), p => p.ParameterType == typeof(ISettingsService));
    }

    [Fact]
    public void Once_Stream_Studio_closes_they_are_off_and_nothing_turns_them_on()
    {
        var keys = NewKeys();
        keys.StartTest();
        var seen = Record(keys);

        keys.Dispose();

        Assert.Equal(SoundKeysState.Off, keys.State);
        Assert.False(_engine.HasListeners);
        Assert.False(_relay.HasListeners);
        keys.StartTest();
        _engine.SetStreaming(true);
        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(SoundKeysState.Off, keys.State);
        Assert.Empty(seen);
    }

    [Fact]
    public void The_state_says_what_it_means()
    {
        var end = _time.GetUtcNow();

        Assert.False(SoundKeysState.Off.On);
        Assert.True(new SoundKeysState(true, null, null).On);
        Assert.True(new SoundKeysState(false, end, null) is { On: true, InGrace: true, Testing: false, Live: false });
        Assert.True(new SoundKeysState(false, null, end) is { On: true, InGrace: false, Testing: true, Live: false });
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => new SoundKeys(null!, _relay, _time, NullLogger<SoundKeys>.Instance));
        Assert.Throws<ArgumentNullException>(() => new SoundKeys(_engine, null!, _time, NullLogger<SoundKeys>.Instance));
        Assert.Throws<ArgumentNullException>(() => new SoundKeys(_engine, _relay, null!, NullLogger<SoundKeys>.Instance));
        Assert.Throws<ArgumentNullException>(() => new SoundKeys(_engine, _relay, _time, null!));
    }

    private SoundKeys NewKeys() => new(_engine, _relay, _time, NullLogger<SoundKeys>.Instance);

    private static List<SoundKeysState> Record(SoundKeys keys)
    {
        var seen = new List<SoundKeysState>();
        keys.Changed += (_, _) => seen.Add(keys.State);
        return seen;
    }

    /// <summary>The video engine or OBS: only whether the stream is going out matters here.</summary>
    private sealed class FakeEngine : IObsController
    {
        public ObsStatus Status { get; set; } = ObsStatus.Disconnected;

        public bool HasListeners => StatusChanged is not null;

        public bool HasBackup => false;

        public event EventHandler? StatusChanged;

        public void SetStreaming(bool streaming)
        {
            Status = Status with { Streaming = streaming };
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<ObsStatus> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(Status);

        public Task<ObsStatus> TestConnectionAsync(string host, int port, string? password, CancellationToken cancellationToken = default) => Task.FromResult(Status);

        public Task DisconnectAsync() => Task.CompletedTask;

        public Task StartStreamingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopStreamingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<ObsSetupResult> SetUpAsync(ObsSetupOptions options, IProgress<ObsSetupStep>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ObsSetupResult(false, [], []));

        public Task<bool> RestoreBackupAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>The relay: only its phase matters here.</summary>
    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status { get; set; } = RelayStatus.Initial;

        public bool HasListeners => StatusChanged is not null;

        public DateTimeOffset? LiveSince => null;

        public string ObsServerUrl => "rtmp://127.0.0.1:1935";

        public string ObsStreamKey => "stream-test";

        public event EventHandler? StatusChanged;

        public event EventHandler? Changed { add { } remove { } }

        public void SetPhase(RelayPhase phase)
        {
            Status = Status with { Phase = phase };
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));

        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, "");
    }
}
