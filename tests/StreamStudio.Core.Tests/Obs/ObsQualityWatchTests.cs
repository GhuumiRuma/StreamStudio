using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Engine;
using StreamStudio.Core.Tests.Presentation;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>The built-in engine's quality is read as soon as it is ready, however late the engine starts.</summary>
public sealed class ObsQualityWatchTests : IDisposable
{
    private static readonly ObsCapabilities Caps = new("29.1.3", "5.2.3", 1, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-quality-" + Guid.NewGuid().ToString("N"));
    private readonly CountingTime _time = new(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
    private int _advanced;
    private readonly AppPaths _paths;
    private readonly TestSettings _settings = new();
    private readonly StubInterface _connection;
    private readonly ObsQualityService _quality;
    private int _calls;
    private int _startingAnswers;

    public ObsQualityWatchTests()
    {
        _paths = AppPaths.ForRoot(_root);
        _paths.EnsureCreated();
        _settings.Current.VideoEngine = VideoEngineKind.BuiltIn;
        _connection = StubInterface.Of(StubInterface.Create<IObsConnection>());
        _connection.Set("IsConnected", false).Set("Capabilities", Caps).On("RequestBatchAsync", _ => Answer());
        _quality = new ObsQualityService((IObsConnection)(object)_connection, new TestObsProcess(null), StubInterface.Create<IObsProfile>(), _settings, _paths, _time, NullLogger<ObsQualityService>.Instance);
    }

    public void Dispose()
    {
        _quality.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void Losing_the_engine_twice_says_so_once_and_a_listener_that_throws_is_only_logged()
    {
        var log = new CaptureLogger<ObsQualityService>();
        using var quality = new ObsQualityService((IObsConnection)(object)_connection, new TestObsProcess(null), StubInterface.Create<IObsProfile>(), _settings, _paths, _time, log);
        var seen = new List<string?>();
        quality.Changed += (sender, _) =>
        {
            Assert.Same(quality, sender);
            seen.Add(quality.Current.Problem);
        };

        _connection.Raise("Disconnected");
        _connection.Raise("Disconnected");
        Assert.Equal([ObsQualityState.EngineStarting.Problem], seen);

        var later = 0;
        quality.Changed += (_, _) => throw new InvalidOperationException("The page broke.");
        quality.Changed += (_, _) => later++;
        _settings.Current.VideoEngine = VideoEngineKind.OwnObs;
        _connection.Raise("Disconnected");

        Assert.Equal(ObsQualityState.NotConnected.Problem, quality.Current.Problem);
        Assert.Equal(2, seen.Count);
        Assert.Equal(0, later);
        Assert.Contains(log.Messages, m => m.StartsWith("Debug: An OBS quality listener failed.", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_panel_opened_before_the_engine_connects_gets_the_quality_when_it_connects()
    {
        _quality.Watch();
        Assert.Equal(0, _calls);

        Connect();

        await WaitForAsync(() => _quality.Current.Info is not null);
        Assert.Null(_quality.Current.Problem);
    }

    [Fact]
    public async Task Nothing_is_read_on_connecting_when_nobody_is_watching()
    {
        Connect();

        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(0, _calls);
    }

    [Fact]
    public async Task An_engine_that_is_still_starting_is_asked_again_until_it_answers()
    {
        _startingAnswers = 2;
        _connection.Set("IsConnected", true);

        var first = await _quality.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Null(first.Info);
        await WaitForAsync(() => _quality.Current.Info is not null);
        Assert.Null(_quality.Current.Problem);
        Assert.Equal(3, _calls);
    }

    [Fact]
    public async Task An_engine_that_stays_starting_is_asked_for_about_ten_seconds_and_then_left_alone()
    {
        _startingAnswers = int.MaxValue;
        _connection.Set("IsConnected", true);

        await _quality.RefreshAsync(TestContext.Current.CancellationToken);
        await QuiesceAsync();

        var calls = Volatile.Read(ref _calls);
        Assert.InRange(calls, 5, 14);
        _time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(calls, Volatile.Read(ref _calls));
    }

    [Fact]
    public async Task A_reconnect_while_the_engine_is_still_starting_gets_its_own_ten_seconds()
    {
        _startingAnswers = int.MaxValue;
        _connection.Set("IsConnected", true);
        await _quality.RefreshAsync(TestContext.Current.CancellationToken);
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (Volatile.Read(ref _calls) < 8 && DateTime.UtcNow < limit) await StepAsync();

        var before = Volatile.Read(ref _calls);
        Connect();
        await QuiesceAsync();

        // Left alone, the first loop would have stopped about two seconds later.
        Assert.True(Volatile.Read(ref _calls) - before >= 8, $"Only {Volatile.Read(ref _calls) - before} more reads after the reconnect.");
    }

    private void Connect()
    {
        _connection.Set("IsConnected", true);
        _connection.Raise("Connected");
    }

    private Task<IReadOnlyList<ObsBatchResult>> Answer()
    {
        Interlocked.Increment(ref _calls);
        if (_startingAnswers > 0)
        {
            _startingAnswers--;
            return Task.FromException<IReadOnlyList<ObsBatchResult>>(new ObsRequestException("GetVideoSettings", 207, null));
        }

        var video = JsonSerializer.SerializeToElement(new { baseWidth = 1920, baseHeight = 1080, outputWidth = 1920, outputHeight = 1080, fpsNumerator = 30, fpsDenominator = 1 });
        var none = JsonSerializer.SerializeToElement(new { });
        IReadOnlyList<ObsBatchResult> results =
        [
            new("GetVideoSettings", true, 100, null, video),
            new("GetProfileParameter", true, 100, null, none),
            new("GetProfileParameter", true, 100, null, none),
            new("GetProfileParameter", true, 100, null, none),
            new("GetProfileParameter", true, 100, null, none),
        ];
        return Task.FromResult(results);
    }

    private async Task WaitForAsync(Func<bool> done)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!done() && DateTime.UtcNow < limit) await StepAsync();

        Assert.True(done(), "The quality was never read.");
    }

    /// <summary>Moves the fake clock one second, but only once the retry loop is waiting on it; otherwise gives it a moment.</summary>
    private async Task StepAsync()
    {
        if (_time.Timers > _advanced)
        {
            _advanced++;
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        else
        {
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Keeps the clock moving until nothing has been waiting on it for a while.</summary>
    private async Task QuiesceAsync()
    {
        var armedBy = DateTime.UtcNow.AddSeconds(5);
        while (_time.Timers <= _advanced && DateTime.UtcNow < armedBy) await Task.Delay(1, TestContext.Current.CancellationToken);
        var idleSince = DateTime.UtcNow;
        while (DateTime.UtcNow - idleSince < TimeSpan.FromSeconds(1))
        {
            if (_time.Timers > _advanced) idleSince = DateTime.UtcNow;
            await StepAsync();
        }
    }

    private sealed class CountingTime(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private int _timers;

        public int Timers => Volatile.Read(ref _timers);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref _timers);
            return timer;
        }
    }
}
