using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Obs;

[Collection("ObsPreviewService timing")]
public sealed class ObsPreviewServiceTests
{
    [Theory]
    [InlineData(2, 0, 500)]
    [InlineData(60, 0, 150)]
    [InlineData(0, 0, 1000)]
    [InlineData(-1, 0, 1000)]
    [InlineData(2, 250, 1000)]
    [InlineData(2, 3000, 10000)]
    public void NextDelayHonorsFrameRateLatencyFloorAndCeiling(double fps, int latencyMs, int expectedMs) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), ObsPreviewSchedule.NextDelay(fps, TimeSpan.FromMilliseconds(latencyMs)));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 10)]
    [InlineData(10, 10)]
    public void BackoffGrowsToTenSecondMaximum(int failures, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), ObsPreviewSchedule.Backoff(failures));

    [Theory]
    [InlineData("data:image/jpg;base64,abc", "data:image/jpeg;base64,abc")]
    [InlineData("data:image/jpeg;base64,abc", "data:image/jpeg;base64,abc")]
    [InlineData("data:image/png;base64,abc", "data:image/png;base64,abc")]
    [InlineData("http://example/image.jpg", null)]
    [InlineData("", null)]
    public void NormalizeDataUrlAcceptsOnlyDataUrlsAndFixesJpgMime(string? input, string? expected) =>
        Assert.Equal(expected, ObsPreviewSchedule.NormalizeDataUrl(input));

    [Fact]
    public async Task FeedRequestsScreenshotAndNormalizesImage()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        using var preview = new ObsPreviewService(controller, studio, new TestVisibility(), TimeProvider.System, NullLogger<ObsPreviewService>.Instance);

        using var feed = preview.OpenFeed(new ObsPreviewOptions(Width: 123, Fps: 1, Quality: 55));
        await EventuallyAsync(() => feed.Image is not null);

        Assert.StartsWith("data:image/jpeg;", feed.Image, StringComparison.Ordinal);
        var payload = server.Payload("GetSourceScreenshot");
        Assert.Equal("Scene", payload.GetProperty("sourceName").GetString());
        Assert.Equal(123, payload.GetProperty("imageWidth").GetInt32());
        Assert.Equal(55, payload.GetProperty("imageCompressionQuality").GetInt32());
    }

    [Fact]
    public async Task Two_pictures_of_the_same_scene_at_the_same_size_cost_one_screenshot()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        // Both pictures open while the app is hidden and the clock stands still, so the first capture can't finish before the second feed
        // exists, and no later tick can fall inside a slow run.
        var visibility = new TestVisibility(false);
        using var preview = new ObsPreviewService(controller, studio, visibility, new FakeTimeProvider(), NullLogger<ObsPreviewService>.Instance);

        using var first = preview.OpenFeed(new ObsPreviewOptions(Width: 300, Fps: 1, Quality: 60));
        using var second = preview.OpenFeed(new ObsPreviewOptions(Width: 300, Fps: 1, Quality: 60));
        visibility.SetVisible(true);
        await EventuallyAsync(() => first.Image is not null && second.Image is not null);

        Assert.Equal(1, server.RequestTypes.Count(type => type == "GetSourceScreenshot"));
    }

    [Fact]
    public async Task FeedDoesNotRequestWhilePausedOrHiddenThenResumes()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var visibility = new TestVisibility(false);
        using var preview = new ObsPreviewService(controller, studio, visibility, TimeProvider.System, NullLogger<ObsPreviewService>.Instance);

        using var feed = preview.OpenFeed(new ObsPreviewOptions(Fps: 10));
        feed.SetPaused(true);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("GetSourceScreenshot", server.RequestTypes);

        visibility.SetVisible(true);
        feed.SetPaused(false);
        await EventuallyAsync(() => server.RequestTypes.Contains("GetSourceScreenshot"));
    }

    [Fact]
    public async Task MissingScreenshotCapabilityReportsProblemWithoutRequesting()
    {
        var requests = FakeObsServer.AllRequestTypes.Where(r => r != "GetSourceScreenshot").ToArray();
        await using var server = await FakeObsServer.StartAsync(availableRequests: requests);
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        using var preview = new ObsPreviewService(controller, studio, new TestVisibility(), TimeProvider.System, NullLogger<ObsPreviewService>.Instance);

        using var feed = preview.OpenFeed();
        await EventuallyAsync(() => feed.Problem is not null);

        Assert.Contains("can't send a picture", feed.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("GetSourceScreenshot", server.RequestTypes);
    }

    [Fact]
    public async Task ThumbnailWatchCapturesScenesOnlyWhileWatched()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        using var preview = new ObsPreviewService(controller, studio, new TestVisibility(), TimeProvider.System, NullLogger<ObsPreviewService>.Instance);

        using (preview.WatchThumbnails())
        {
            await EventuallyAsync(() => preview.GetThumbnail("Scene") is not null);
            Assert.StartsWith("data:image/jpeg;", preview.GetThumbnail("Scene"), StringComparison.Ordinal);
        }

        server.ClearRequests();
        preview.InvalidateThumbnail("Other");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("GetSourceScreenshot", server.RequestTypes);
    }

    [Fact]
    public async Task FeedDropsTheOldPictureWhenObsHasNoSceneOnAirAndResumesWhenOneIsPicked()
    {
        await using var server = await FakeObsServer.StartAsync(configure: s => s.AddScene("Other"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        using var preview = new ObsPreviewService(controller, studio, new TestVisibility(), TimeProvider.System, NullLogger<ObsPreviewService>.Instance);
        using var feed = preview.OpenFeed(new ObsPreviewOptions(Fps: 10));
        await EventuallyAsync(() => feed.Image is not null);

        server.ProgramScene = null;
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        await EventuallyAsync(() => feed.Image is null && feed.Problem is not null);
        Assert.Equal(ObsPreviewService.NothingOnAirProblem, feed.Problem);

        // obs-websocket 5.2.3 crashes OBS if asked for the program scene while none is on air.
        Assert.DoesNotContain("GetCurrentProgramScene", server.RequestTypes);
        Assert.DoesNotContain("GetCurrentPreviewScene", server.RequestTypes);

        server.ClearRequests();
        await studio.SwitchToSceneAsync("Other", TestContext.Current.CancellationToken);
        await EventuallyAsync(() => feed.Image is not null && feed.Problem is null);
        Assert.Contains(server.Payloads("GetSourceScreenshot"), p => p.GetProperty("sourceName").GetString() == "Other");
    }

    [Fact]
    public async Task A_picture_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = CreateStudio(controller);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        var visibility = new TestVisibility(false);
        var log = new CaptureLogger<ObsPreviewService>();
        using var preview = new ObsPreviewService(controller, studio, visibility, TimeProvider.System, log);
        using var feed = preview.OpenFeed(new ObsPreviewOptions(Fps: 1));
        var later = 0;
        feed.Changed += (sender, _) =>
        {
            Assert.Same(feed, sender);
            throw new InvalidOperationException("The page broke.");
        };
        feed.Changed += (_, _) => Interlocked.Increment(ref later);

        visibility.SetVisible(true);

        await EventuallyAsync(() => feed.Image is not null && log.Messages.Any(m => m.StartsWith("Debug: A preview listener failed while a picture was updated", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal)));
        Assert.Equal(0, Volatile.Read(ref later));
    }

    private static ObsStudioService CreateStudio(IObsConnection connection) =>
        new(connection, new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < until)
        {
            if (condition()) return;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}

[CollectionDefinition("ObsPreviewService timing", DisableParallelization = true)]
public sealed class ObsPreviewServiceCollection;
