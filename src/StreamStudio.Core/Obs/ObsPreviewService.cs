using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Obs;

/// <summary>What a live picture shows and how often. <see cref="SourceName"/> null = what viewers see (the program scene).</summary>
public sealed record ObsPreviewOptions(string? SourceName = null, int Width = 960, double Fps = 3, int Quality = 70);

/// <summary>A live picture from OBS. Dispose it when it's off screen.</summary>
public interface IObsPreviewFeed : IDisposable, INotifyChanged
{
    /// <summary>The latest picture as a data URL, or null before the first one arrives.</summary>
    string? Image { get; }

    /// <summary>Plain-language reason there's no fresh picture, or null.</summary>
    string? Problem { get; }

    /// <summary>Shows another scene (null = what viewers see).</summary>
    void SetSource(string? sourceName);

    void SetPaused(bool paused);
}

/// <summary>Live pictures and scene thumbnails from OBS, light enough to leave on during a stream.</summary>
public interface IObsPreview
{
    IObsPreviewFeed OpenFeed(ObsPreviewOptions? options = null);

    /// <summary>The last picture of a scene (data URL), or null.</summary>
    string? GetThumbnail(string sceneName);

    event EventHandler? ThumbnailsChanged;

    /// <summary>Keeps scene thumbnails fresh while scene tiles are on screen. Dispose to stop.</summary>
    IDisposable WatchThumbnails();

    /// <summary>Takes a new thumbnail of a scene soon (after it was edited).</summary>
    void InvalidateThumbnail(string sceneName);
}

/// <summary>The timing rules for live pictures, kept pure so they can be tested.</summary>
public static class ObsPreviewSchedule
{
    public static readonly TimeSpan MinimumDelay = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan MaximumDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ShowingThumbnailInterval = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan OtherThumbnailSpacing = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan ProgramThumbnailFromFeedInterval = TimeSpan.FromSeconds(2);
    public const int ThumbnailWidth = 320;
    public const int ThumbnailQuality = 60;

    /// <summary>
    /// Time from the start of one picture to the start of the next: the frame rate asked for, but never so fast
    /// that OBS spends more than a quarter of the time making pictures.
    /// </summary>
    public static TimeSpan NextDelay(double fps, TimeSpan latency)
    {
        var interval = fps > 0 && double.IsFinite(fps) ? 1.0 / Math.Min(fps, 10) : 1.0;
        var seconds = Math.Max(interval, 4 * Math.Max(0, latency.TotalSeconds));
        return TimeSpan.FromSeconds(Math.Clamp(seconds, MinimumDelay.TotalSeconds, MaximumDelay.TotalSeconds));
    }

    /// <summary>Waits 1, 2, 4, then 10 seconds after failures in a row.</summary>
    public static TimeSpan Backoff(int failuresInARow) => failuresInARow switch
    {
        <= 1 => TimeSpan.FromSeconds(1),
        2 => TimeSpan.FromSeconds(2),
        3 => TimeSpan.FromSeconds(4),
        _ => TimeSpan.FromSeconds(10),
    };

    /// <summary>obs-websocket says "image/jpg"; browsers expect "image/jpeg".</summary>
    public static string? NormalizeDataUrl(string? data)
    {
        if (string.IsNullOrEmpty(data) || !data.StartsWith("data:", StringComparison.Ordinal)) return null;
        return data.StartsWith("data:image/jpg;", StringComparison.OrdinalIgnoreCase) ? "data:image/jpeg;" + data["data:image/jpg;".Length..] : data;
    }
}

/// <summary>
/// One loop makes every picture, one at a time, so OBS never gets more than one screenshot request at once.
/// Pictures stop when nothing is on screen, when the window is minimized, and when OBS isn't connected.
/// </summary>
internal sealed class ObsPreviewService : IObsPreview, IDisposable
{
    internal const string NothingOnAirProblem = "OBS isn't showing any scene to viewers right now. Pick a scene to show it.";

    private readonly IObsConnection _obs;
    private readonly IObsStudio _studio;
    private readonly IAppVisibility _visibility;
    private readonly TimeProvider _time;
    private readonly ILogger<ObsPreviewService> _logger;

    private void LogListenerFailure(Exception ex) => _logger.LogDebug(ex, "A preview listener failed while a picture was updated");
    private readonly object _gate = new();
    private readonly List<Feed> _feeds = [];
    private readonly Dictionary<string, Thumbnail> _thumbnails = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private int _thumbnailWatchers;
    private bool _loopRunning;
    private DateTimeOffset _lastOtherThumbnail = DateTimeOffset.MinValue;
    private DateTimeOffset _lastThumbnailEvent = DateTimeOffset.MinValue;
    private bool _disposed;

    public ObsPreviewService(IObsConnection obs, IObsStudio studio, IAppVisibility visibility, TimeProvider time, ILogger<ObsPreviewService> logger)
    {
        _obs = obs;
        _studio = studio;
        _visibility = visibility;
        _time = time;
        _logger = logger;
        _obs.Connected += OnWake;
        _obs.Disconnected += OnDisconnected;
        _visibility.Changed += OnWake;
        _studio.StateChanged += OnWake;
    }

    public event EventHandler? ThumbnailsChanged;

    public IObsPreviewFeed OpenFeed(ObsPreviewOptions? options = null)
    {
        var feed = new Feed(this, options ?? new ObsPreviewOptions());
        lock (_gate) _feeds.Add(feed);
        EnsureLoop();
        return feed;
    }

    public string? GetThumbnail(string sceneName)
    {
        lock (_gate) return _thumbnails.TryGetValue(sceneName, out var thumbnail) ? thumbnail.Image : null;
    }

    public IDisposable WatchThumbnails()
    {
        lock (_gate) _thumbnailWatchers++;
        EnsureLoop();
        return new Lease(() =>
        {
            lock (_gate) _thumbnailWatchers = Math.Max(0, _thumbnailWatchers - 1);
        });
    }

    public void InvalidateThumbnail(string sceneName)
    {
        lock (_gate)
        {
            if (_thumbnails.TryGetValue(sceneName, out var thumbnail)) thumbnail.Stale = true;
            else _thumbnails[sceneName] = new Thumbnail { Stale = true };
        }

        Signal();
    }

    private void OnWake(object? sender, EventArgs e) => Signal();

    private void OnDisconnected(object? sender, EventArgs e)
    {
        Feed[] feeds;
        lock (_gate) feeds = _feeds.ToArray();
        foreach (var feed in feeds) feed.SetResult(null, "OBS isn't connected.", keepImage: true);
        Signal();
    }

    private void Signal()
    {
        try
        {
            if (_signal.CurrentCount == 0) _signal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void EnsureLoop()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_loopRunning)
            {
                Signal();
                return;
            }

            _loopRunning = true;
        }

        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        var token = _lifetime.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                Work? work;
                TimeSpan wait;
                lock (_gate)
                {
                    if (_feeds.Count == 0 && _thumbnailWatchers == 0)
                    {
                        _loopRunning = false;
                        return;
                    }

                    (work, wait) = PickWork(_time.GetUtcNow());
                }

                if (work is null)
                {
                    await _signal.WaitAsync(wait, token).ConfigureAwait(false);
                    continue;
                }

                await RunAsync(work, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The OBS live picture stopped unexpectedly.");
        }

        lock (_gate) _loopRunning = false;
    }

    private sealed record Work(string SourceName, int Width, int Quality, Feed? Feed, bool Thumbnail);

    /// <summary>Chooses the next picture to take (feeds first), or how long to wait. Called under the lock.</summary>
    private (Work? Work, TimeSpan Wait) PickWork(DateTimeOffset now)
    {
        var idle = TimeSpan.FromSeconds(1);
        if (!_visibility.IsVisible) return (null, idle);
        if (!_obs.IsConnected) return (null, idle);
        var capabilities = _obs.Capabilities;
        if (!capabilities.CanScreenshot)
        {
            foreach (var feed in _feeds) feed.SetResultUnlocked(null, "Your OBS can't send a picture to Stream Studio. Updating OBS fixes this.", keepImage: false);
            return (null, TimeSpan.FromSeconds(5));
        }

        var state = _studio.State;
        var program = state.ProgramScene;
        var next = now + idle;

        // OBS can be left with no scene on air (Studio Mode right after switching scene collections). Don't keep
        // showing the last picture as if viewers still saw it.
        var nothingOnAir = program is null && state.Connected && !state.Loading && state.Scenes.Count > 0;

        Feed? dueFeed = null;
        foreach (var feed in _feeds)
        {
            if (feed.Paused) continue;
            if ((feed.SourceName ?? program) is null)
            {
                if (nothingOnAir) feed.SetResultUnlocked(null, NothingOnAirProblem, keepImage: false);
                continue;
            }

            if (feed.NextDue <= now && (dueFeed is null || feed.NextDue < dueFeed.NextDue)) dueFeed = feed;
            if (feed.NextDue < next) next = feed.NextDue;
        }

        if (dueFeed is not null)
        {
            // One picture serves every feed of the same source: take it as large and as sharp as the most demanding one wants.
            var source = (dueFeed.SourceName ?? program)!;
            var sameSource = _feeds.Where(f => !f.Paused && string.Equals(f.SourceName ?? program, source, StringComparison.Ordinal)).ToList();
            return (new Work(source, sameSource.Max(f => f.Options.Width), sameSource.Max(f => f.Options.Quality), dueFeed, false), TimeSpan.Zero);
        }

        if (_thumbnailWatchers > 0 && state.Scenes.Count > 0)
        {
            var programFeedRunning = _feeds.Any(f => !f.Paused && f.SourceName is null);
            foreach (var scene in state.Scenes)
            {
                _thumbnails.TryGetValue(scene.Name, out var thumbnail);
                var showing = string.Equals(scene.Name, program, StringComparison.Ordinal) || (state.StudioMode && string.Equals(scene.Name, state.PreviewScene, StringComparison.Ordinal));
                DateTimeOffset due;
                if (showing)
                {
                    if (string.Equals(scene.Name, program, StringComparison.Ordinal) && programFeedRunning && thumbnail?.Image is not null) continue;
                    due = thumbnail?.Image is null || thumbnail.Stale ? now : thumbnail.TakenAt + ObsPreviewSchedule.ShowingThumbnailInterval;
                }
                else
                {
                    // Scenes viewers can't see are pictured once (and again after an edit): taking a picture briefly "shows" their sources in OBS.
                    if (thumbnail is { Image: not null, Stale: false }) continue;
                    if (thumbnail is { FailedAt: { } failedAt } && now - failedAt < TimeSpan.FromSeconds(30)) continue;
                    due = _lastOtherThumbnail + ObsPreviewSchedule.OtherThumbnailSpacing;
                }

                if (due <= now)
                {
                    if (!showing) _lastOtherThumbnail = now;
                    return (new Work(scene.Name, ObsPreviewSchedule.ThumbnailWidth, ObsPreviewSchedule.ThumbnailQuality, null, true), TimeSpan.Zero);
                }

                if (due < next) next = due;
            }
        }

        var wait = next - now;
        return (null, wait < TimeSpan.FromMilliseconds(10) ? TimeSpan.FromMilliseconds(10) : wait > idle ? idle : wait);
    }

    private async Task RunAsync(Work work, CancellationToken token)
    {
        var started = _time.GetTimestamp();
        var startedAt = _time.GetUtcNow();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var format = _obs.Capabilities.ScreenshotFormat ?? "jpg";
            var request = new JsonObject
            {
                ["sourceName"] = work.SourceName,
                ["imageFormat"] = format,
                ["imageWidth"] = Math.Clamp(work.Width, 8, 4096),
            };
            if (!string.Equals(format, "png", StringComparison.OrdinalIgnoreCase)) request["imageCompressionQuality"] = Math.Clamp(work.Quality, 1, 100);
            var response = await _obs.RequestAsync("GetSourceScreenshot", request, timeout.Token).ConfigureAwait(false);
            var image = ObsPreviewSchedule.NormalizeDataUrl(ObsSources.ReadString(response, "imageData"));
            var latency = _time.GetElapsedTime(started);
            if (work.Feed is { } feed)
            {
                feed.Succeeded(image, startedAt + ObsPreviewSchedule.NextDelay(feed.Options.Fps, latency));
                ShareWithMatchingFeeds(feed, work, image, startedAt, latency);
                if (feed.SourceName is null && image is not null) StoreThumbnail(work.SourceName, image, fromFeed: true);
            }
            else if (image is not null)
            {
                StoreThumbnail(work.SourceName, image, fromFeed: false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var missing = ex is ObsRequestException { Code: ObsRequestException.ResourceNotFound };
            if (work.Feed is { } feed)
            {
                feed.Failed(missing ? "That scene isn't in OBS any more." : "Can't get the picture from OBS right now.", startedAt);
            }
            else
            {
                lock (_gate)
                {
                    if (!_thumbnails.TryGetValue(work.SourceName, out var thumbnail)) _thumbnails[work.SourceName] = thumbnail = new Thumbnail();
                    thumbnail.FailedAt = _time.GetUtcNow();
                    thumbnail.TakenAt = _time.GetUtcNow();
                }
            }

            _logger.LogDebug(ex, "OBS didn't send a picture.");
        }
    }

    /// <summary>
    /// Every other live picture of the same thing at the same size gets this picture too, so two places showing the
    /// same scene cost OBS one screenshot, not two.
    /// </summary>
    private void ShareWithMatchingFeeds(Feed taken, Work work, string? image, DateTimeOffset startedAt, TimeSpan latency)
    {
        if (image is null) return;
        List<Feed> matching;
        lock (_gate)
        {
            var program = _studio.State.ProgramScene;
            matching = _feeds.Where(f => !ReferenceEquals(f, taken)
                && !f.Paused
                && f.Options.Width <= work.Width
                && f.Options.Quality <= work.Quality
                && string.Equals(f.SourceName ?? program, work.SourceName, StringComparison.Ordinal)).ToList();
        }

        foreach (var feed in matching) feed.Succeeded(image, startedAt + ObsPreviewSchedule.NextDelay(feed.Options.Fps, latency));
    }

    private void StoreThumbnail(string sceneName, string image, bool fromFeed)
    {
        var now = _time.GetUtcNow();
        bool raise;
        lock (_gate)
        {
            if (!_thumbnails.TryGetValue(sceneName, out var thumbnail)) _thumbnails[sceneName] = thumbnail = new Thumbnail();
            if (fromFeed && thumbnail.Image is not null && !thumbnail.Stale && now - thumbnail.TakenAt < ObsPreviewSchedule.ProgramThumbnailFromFeedInterval) return;
            thumbnail.Image = image;
            thumbnail.TakenAt = now;
            thumbnail.Stale = false;
            thumbnail.FailedAt = null;
            raise = _thumbnailWatchers > 0 && now - _lastThumbnailEvent >= TimeSpan.FromMilliseconds(500);
            if (raise) _lastThumbnailEvent = now;
        }

        if (raise) ThumbnailsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveFeed(Feed feed)
    {
        lock (_gate) _feeds.Remove(feed);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _obs.Connected -= OnWake;
        _obs.Disconnected -= OnDisconnected;
        _visibility.Changed -= OnWake;
        _studio.StateChanged -= OnWake;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private sealed class Thumbnail
    {
        public string? Image { get; set; }
        public DateTimeOffset TakenAt { get; set; }
        public bool Stale { get; set; }
        public DateTimeOffset? FailedAt { get; set; }
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) release();
        }
    }

    private sealed class Feed(ObsPreviewService owner, ObsPreviewOptions options) : IObsPreviewFeed
    {
        private int _failures;
        private int _disposed;

        public ObsPreviewOptions Options { get; } = options;
        public string? SourceName { get; private set; } = options.SourceName;
        public bool Paused { get; private set; }
        public DateTimeOffset NextDue { get; private set; } = DateTimeOffset.MinValue;
        public string? Image { get; private set; }
        public string? Problem { get; private set; }

        public event EventHandler? Changed;

        public void SetSource(string? sourceName)
        {
            lock (owner._gate)
            {
                if (string.Equals(SourceName, sourceName, StringComparison.Ordinal)) return;
                SourceName = sourceName;
                NextDue = DateTimeOffset.MinValue;
                _failures = 0;
            }

            owner.Signal();
        }

        public void SetPaused(bool paused)
        {
            lock (owner._gate)
            {
                if (Paused == paused) return;
                Paused = paused;
                if (!paused) NextDue = DateTimeOffset.MinValue;
            }

            owner.Signal();
        }

        public void Succeeded(string? image, DateTimeOffset nextDue)
        {
            lock (owner._gate)
            {
                _failures = 0;
                NextDue = nextDue;
                if (image is not null) Image = image;
                Problem = null;
            }

            Raise();
        }

        public void Failed(string problem, DateTimeOffset startedAt)
        {
            bool raise;
            lock (owner._gate)
            {
                _failures++;
                NextDue = startedAt + ObsPreviewSchedule.Backoff(_failures);
                raise = _failures >= 2 && !string.Equals(Problem, problem, StringComparison.Ordinal);
                if (_failures >= 2) Problem = problem;
            }

            if (raise) Raise();
        }

        public void SetResult(string? image, string? problem, bool keepImage)
        {
            lock (owner._gate) SetResultUnlocked(image, problem, keepImage, raise: false);
            Raise();
        }

        public void SetResultUnlocked(string? image, string? problem, bool keepImage, bool raise = true)
        {
            var changed = !string.Equals(Problem, problem, StringComparison.Ordinal) || (!keepImage && Image != image);
            Problem = problem;
            if (!keepImage) Image = image;
            if (changed && raise) _ = Task.Run(Raise);
        }

        private void Raise()
        {
            try
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                // A closed page can't stop the pictures for everyone else.
                owner.LogListenerFailure(ex);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.RemoveFeed(this);
        }
    }
}
