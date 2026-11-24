using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Studio;

public sealed class StudioServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-studio-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public async Task DebouncesAndFlushesStudioFile()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var time = new FakeTimeProvider();
        var service = new StudioService(paths, time, NullLogger<StudioService>.Instance);
        service.Update(StudioAreas.Chat, s => s.Chat.MaxMessages = 75);
        Assert.False(File.Exists(paths.StudioFile));
        time.Advance(TimeSpan.FromMilliseconds(501));
        await Task.Delay(50);
        Assert.True(File.Exists(paths.StudioFile));
        Assert.Equal(50, service.Current.Chat.MaxMessages);
        service.Update(StudioAreas.Chat, s => s.Chat.MaxMessages = 2);
        await service.FlushAsync();
        Assert.Contains("\"maxMessages\": 2", File.ReadAllText(paths.StudioFile));
    }

    [Fact]
    public async Task Confirmed_save_reports_failure_and_can_retry()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        using var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        service.Update(StudioAreas.Chat, s => s.Chat.MaxMessages = 17);
        Directory.CreateDirectory(paths.StudioFile);

        Assert.False(await service.FlushAndConfirmAsync());
        Directory.Delete(paths.StudioFile);
        Assert.True(await service.FlushAndConfirmAsync());
        Assert.Contains("\"maxMessages\": 17", File.ReadAllText(paths.StudioFile));
    }

    [Fact]
    public async Task Confirmed_save_after_dispose_says_no_and_writes_nothing()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        service.Dispose();
        if (File.Exists(paths.StudioFile)) File.Delete(paths.StudioFile);

        Assert.False(await service.FlushAndConfirmAsync());
        Assert.False(File.Exists(paths.StudioFile));
    }

    [Fact]
    public async Task Flush_waits_for_a_save_the_timer_already_started_so_quitting_cannot_beat_it()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        using var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        var gate = (SemaphoreSlim)typeof(StudioService).GetField("_saveGate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(service)!;
        await gate.WaitAsync(TestContext.Current.CancellationToken);

        // The change is already taken by a save that is still writing, so nothing is dirty.
        var flush = service.FlushAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(flush.IsCompleted);

        gate.Release();
        await flush.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Flush_also_waits_for_a_save_that_took_the_change_but_has_not_reached_the_write_yet()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        using var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        var inFlight = typeof(StudioService).GetField("_savesInFlight", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(inFlight);
        inFlight.SetValue(service, 1);

        var flush = service.FlushAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(flush.IsCompleted);

        inFlight.SetValue(service, 0);
        await flush.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Stale_confirmed_save_cannot_overwrite_a_newer_snapshot()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        using var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        var gate = (SemaphoreSlim)typeof(StudioService).GetField("_saveGate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(service)!;
        await gate.WaitAsync();
        service.Update(StudioAreas.Chat, s => s.Chat.MaxMessages = 2);
        var older = service.FlushAndConfirmAsync();
        service.Update(StudioAreas.Chat, s => s.Chat.MaxMessages = 17);
        var newer = service.FlushAndConfirmAsync();
        gate.Release();

        Assert.False(await older);
        Assert.True(await newer);
        Assert.Contains("\"maxMessages\": 17", File.ReadAllText(paths.StudioFile));
    }

    [Fact]
    public void NormalizationPreservesContentButFixesReferencesAndValues()
    {
        var state = StudioState.CreateDefault();
        state.Soundboards.Clear();
        state.Stickers.Add(new Sticker { Id = "same", Opacity = 9, Box = new LayoutBox { Width = 0, Height = -1 }, AutoHideSeconds = 0 });
        state.Stickers.Add(new Sticker { Id = "same" });
        state.StickerGroups.Add(new StickerGroup { StickerIds = ["same", "missing", "same"] });
        state.ActiveScreenId = "missing";
        state.Chat.MaxMessages = 99;
        var normalized = StudioService.Normalize(state);
        Assert.Single(normalized.Soundboards);
        Assert.NotEqual(normalized.Stickers[0].Id, normalized.Stickers[1].Id);
        Assert.Equal(1, normalized.Stickers[0].Opacity);
        Assert.Equal(1, normalized.Stickers[0].Box.Width);
        Assert.Null(normalized.ActiveScreenId);
        Assert.Equal(50, normalized.Chat.MaxMessages);
        Assert.DoesNotContain("missing", normalized.StickerGroups[0].StickerIds);
    }

    [Fact]
    public async Task Sound_groups_and_membership_survive_saving_and_invalid_memberships_become_unassigned()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        using (var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance))
        {
            service.Update(StudioAreas.Soundboards, state =>
            {
                var board = state.Soundboards[0];
                board.Groups.Add(new SoundGroup { Id = "group", Name = "Funny", Color = "#123456" });
                board.Sounds.Add(new SoundItem { Id = "assigned", GroupId = "group", Color = "#ABCDEF" });
                board.Sounds.Add(new SoundItem { Id = "missing", GroupId = "other" });
            });
            await service.FlushAsync();
        }

        using var reloaded = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        var saved = reloaded.Current.Soundboards[0];
        Assert.Equal(("Funny", "#123456"), (saved.Groups[0].Name, saved.Groups[0].Color));
        Assert.Equal("group", saved.Sounds[0].GroupId);
        Assert.Equal("#ABCDEF", saved.Sounds[0].Color);
        Assert.Null(saved.Sounds[1].GroupId);
    }
}

public sealed class StudioActionsTests
{
    [Fact]
    public void StickerGroupsAndScreensWork()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var state = new StudioState
        {
            Stickers = [new Sticker { Id = "a" }, new Sticker { Id = "b", Visible = true }],
            StickerGroups = [new StickerGroup { Id = "g", StickerIds = ["a"], Exclusive = true }],
            Screens = [new Screen { Id = "s" }]
        };
        StudioActions.ShowStickerGroup(state, "g", now);
        Assert.True(state.Stickers[0].Visible);
        Assert.False(state.Stickers[1].Visible);
        Assert.Equal(now, state.Stickers[0].ShownAt);
        StudioActions.ToggleStickerGroup(state, "g", now);
        Assert.False(state.Stickers[0].Visible);
        StudioActions.ToggleScreen(state, "s");
        Assert.Equal("s", state.ActiveScreenId);
        StudioActions.ToggleScreen(state, "s");
        Assert.Null(state.ActiveScreenId);
    }

    [Theory]
    [InlineData(0, true, "00:00")]
    [InlineData(999, true, "00:01")]
    [InlineData(1000, false, "00:01")]
    [InlineData(1001, false, "00:01")]
    [InlineData(3599999, true, "1:00:00")]
    [InlineData(3600000, false, "1:00:00")]
    [InlineData(90061000, false, "25:01:01")]
    public void FormatsTimerEdges(long ms, bool roundUp, string expected) => Assert.Equal(expected, TimerMath.Format(ms, roundUp));

    [Fact]
    public void TimerMathAndActionsFollowContracts()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var timer = new StreamTimer { Id = "t", Kind = TimerKind.Countdown, DurationMs = 10_000 };
        var state = new StudioState { Timers = [timer] };
        StudioActions.StartTimer(state, "t", now);
        Assert.Equal(TimerRunState.Running, timer.State);
        Assert.Equal(5_000, TimerMath.RemainingMs(timer, now.AddSeconds(5)));
        StudioActions.PauseTimer(state, "t", now.AddSeconds(6));
        Assert.Equal(6_000, timer.ElapsedMsBeforeRun);
        StudioActions.AddTimerTime(state, "t", -10_000, now.AddSeconds(6));
        Assert.Equal(0, TimerMath.RemainingMs(timer, now.AddSeconds(6)));
        StudioActions.AddTimerTime(state, "t", 60_000, now.AddSeconds(6));
        Assert.Equal(60_000, TimerMath.RemainingMs(timer, now.AddSeconds(6)));
    }

    [Fact]
    public void GoalActionsClampAndResetCelebration()
    {
        var state = new StudioState { Goals = [new Goal { Id = "g", Target = 10, Current = 11, Celebrated = true }] };
        StudioActions.SetGoal(state, "g", 5);
        Assert.False(state.Goals[0].Celebrated);
        StudioActions.AddToGoal(state, "g", -99);
        Assert.Equal(0, state.Goals[0].Current);
    }
}
