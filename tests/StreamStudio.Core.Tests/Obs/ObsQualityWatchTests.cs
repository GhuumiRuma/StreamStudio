using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Presentation;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>The built-in engine's quality is read as soon as it is ready, however late the engine starts.</summary>
public sealed class ObsQualityWatchTests : IDisposable
{
    private static readonly ObsCapabilities Caps = new("29.1.3", "5.2.3", 1, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-quality-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
    private readonly StubInterface _connection;
    private readonly ObsQualityService _quality;
    private int _calls;
    private int _startingAnswers;

    public ObsQualityWatchTests()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        var settings = new TestSettings();
        settings.Current.VideoEngine = VideoEngineKind.BuiltIn;
        _connection = StubInterface.Of(StubInterface.Create<IObsConnection>());
        _connection.Set("IsConnected", false).Set("Capabilities", Caps).On("RequestBatchAsync", _ => Answer());
        _quality = new ObsQualityService((IObsConnection)(object)_connection, new TestObsProcess(null), StubInterface.Create<IObsProfile>(), settings, paths, _time, NullLogger<ObsQualityService>.Instance);
    }

    public void Dispose()
    {
        _quality.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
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
        for (var i = 0; i < 40; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        var calls = Volatile.Read(ref _calls);
        Assert.InRange(calls, 5, 14);
        _time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(calls, Volatile.Read(ref _calls));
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
        for (var i = 0; i < 400 && !done(); i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(done(), "The quality was never read.");
    }
}
