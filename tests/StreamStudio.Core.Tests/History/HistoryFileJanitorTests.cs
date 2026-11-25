using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.History;

public sealed class HistoryFileJanitorTests : IDisposable
{
    private const string FileA = "0123456789abcdef0123456789abcdef.mp3";

    private readonly UndoHistory _history = new(new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)), NullLogger<UndoHistory>.Instance, null);

    public void Dispose() => _history.Dispose();

    [Fact]
    public async Task Stopping_waits_for_a_clean_up_that_is_still_running()
    {
        var studio = new BlockedStudio();
        var janitor = new HistoryFileJanitor(_history, studio, new NoMedia(), NullLogger<HistoryFileJanitor>.Instance);
        await janitor.StartAsync(TestContext.Current.CancellationToken);
        _history.ReleaseFiles([FileA]);
        await studio.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var stopping = janitor.StopAsync(TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(stopping.IsCompleted);

        studio.Release.SetResult(false);
        await stopping.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Stopping_gives_up_waiting_when_asked_to()
    {
        var studio = new BlockedStudio();
        var janitor = new HistoryFileJanitor(_history, studio, new NoMedia(), NullLogger<HistoryFileJanitor>.Instance);
        await janitor.StartAsync(TestContext.Current.CancellationToken);
        _history.ReleaseFiles([FileA]);
        await studio.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        using var giveUp = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => janitor.StopAsync(giveUp.Token));

        studio.Release.SetResult(false);
    }

    [Fact]
    public async Task A_release_during_a_pass_triggers_exactly_one_more_pass_and_then_the_loop_ends()
    {
        var studio = new BlockedStudio();
        var janitor = new HistoryFileJanitor(_history, studio, new NoMedia(), NullLogger<HistoryFileJanitor>.Instance);
        await janitor.StartAsync(TestContext.Current.CancellationToken);
        _history.ReleaseFiles([FileA]);
        await studio.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        _history.ReleaseFiles([FileA]);
        studio.Release.SetResult(false);

        await janitor.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(2, studio.Calls);
    }

    [Fact]
    public async Task Stopping_with_nothing_running_returns_at_once()
    {
        var janitor = new HistoryFileJanitor(_history, new BlockedStudio(), new NoMedia(), NullLogger<HistoryFileJanitor>.Instance);
        await janitor.StartAsync(TestContext.Current.CancellationToken);

        await janitor.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    private sealed class BlockedStudio : IStudioService
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public StudioState Current { get; } = new();

        public string? LoadWarning => null;

#pragma warning disable CS0067
        public event EventHandler<StudioChangedEventArgs>? Changed;
#pragma warning restore CS0067

        public StudioState Update(string area, Action<StudioState> mutate) => Current;

        public int Calls => Volatile.Read(ref _calls);

        private int _calls;

        public Task<bool> FlushAndConfirmAsync()
        {
            Interlocked.Increment(ref _calls);
            Entered.TrySetResult();
            return Release.Task;
        }
    }

    private sealed class NoMedia : IMediaLibrary
    {
        public Task<MediaImportResult> ImportAsync(Stream content, string originalFileName, MediaKind? expected = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaImportResult> ImportFileAsync(string path, MediaKind? expected = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string? GetPath(string? mediaId) => null;

        public void Delete(string? mediaId)
        {
        }
    }
}
