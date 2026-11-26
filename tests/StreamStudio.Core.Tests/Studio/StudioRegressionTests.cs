using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Studio;

public sealed class StudioRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-studio-reg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public async Task HostedStopAndDisposeFlushChanges()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        service.Update(StudioAreas.Chat, s => s.Chat.Channel = "alexexample");
        await new StoreFlushService<StudioService>(service).StopAsync(CancellationToken.None);
        Assert.Contains("alexexample", File.ReadAllText(paths.StudioFile));
        service.Update(StudioAreas.Chat, s => s.Chat.Channel = "samplechannel");
        service.Dispose();
        Assert.Contains("samplechannel", File.ReadAllText(paths.StudioFile));
    }

    [Fact]
    public async Task SaveFailureStaysDirtyUntilNextFlush()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        Directory.CreateDirectory(paths.StudioFile);
        var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        service.Update(StudioAreas.Chat, s => s.Chat.Channel = "first");
        await service.FlushAsync();
        Directory.Delete(paths.StudioFile);
        await service.FlushAsync();
        Assert.Contains("first", File.ReadAllText(paths.StudioFile));
    }

    [Fact]
    public void ChatSettingsFromAnOlderVersionCarryOver()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        File.WriteAllText(paths.StudioFile, """
            {"schemaVersion":1,"chat":{"enabled":true,"channel":"example_channel","visible":false,
              "box":{"x":100,"y":200,"width":500,"height":700,"rotation":5},"maxMessages":20,"fadeAfterSeconds":30,
              "hideCommands":false,"hideBots":false,"botNames":["helper_bot"],"blockedUsers":["rude_viewer"],
              "fontSize":30,"showBadges":false,"background":"rgba(0,0,0,0.5)"}}
            """);

        using var service = new StudioService(paths, new FakeTimeProvider(), NullLogger<StudioService>.Instance);
        var chat = service.Current.Chat;

        Assert.Equal((true, "example_channel", false), (chat.Enabled, chat.Channel, chat.Visible));
        Assert.Equal((100d, 200d, 500d, 700d, 5d), (chat.Box.X, chat.Box.Y, chat.Box.Width, chat.Box.Height, chat.Box.Rotation));
        Assert.Equal((20, 30, false, false), (chat.MaxMessages, chat.FadeAfterSeconds, chat.HideCommands, chat.HideBots));
        Assert.Equal(["helper_bot"], chat.BotNames);
        Assert.Equal(["rude_viewer"], chat.BlockedUsers);
        Assert.Equal((30d, false, "rgba(0,0,0,0.5)"), (chat.FontSize, chat.ShowBadges, chat.Background));

        // New in 0.6.0: logos show on stream, and chat stays off TikTok's picture.
        Assert.True(chat.ShowPlatformLogos);
        Assert.False(chat.ShowOnTikTok);
    }

    [Fact]
    public void ActionsNoOpUnknownAndCoverTimers()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var state = new StudioState { Timers = [new StreamTimer { Id = "c", DurationMs = 1000, State = TimerRunState.Running, RunningSince = now.AddSeconds(-2) }, new StreamTimer { Id = "to", Kind = TimerKind.CountdownTo, TargetTime = now }, new StreamTimer { Id = "sw", Kind = TimerKind.Stopwatch }] };
        StudioActions.ShowSticker(state, "missing", now);
        StudioActions.ToggleStickerGroup(state, "missing", now);
        StudioActions.AddTimerTime(state, "c", 60_000, now);
        Assert.Equal("01:00", TimerMath.Format(TimerMath.DisplayMs(state.Timers[0], now, null), true));
        StudioActions.PauseTimer(state, "c", now.AddSeconds(10));
        StudioActions.StartTimer(state, "c", now.AddSeconds(20));
        StudioActions.PauseTimer(state, "c", now.AddSeconds(25));
        Assert.True(state.Timers[0].ElapsedMsBeforeRun >= 5000);
        StudioActions.AddTimerTime(state, "to", 5000, now);
        Assert.Equal(now.AddSeconds(5), state.Timers[1].TargetTime);
        StudioActions.AddTimerTime(state, "sw", 5000, now);
        Assert.Equal(0, state.Timers[2].AddedMs);
        StudioActions.AddTimerTime(state, "c", -999_999, now);
        Assert.Equal(0, TimerMath.RemainingMs(state.Timers[0], now));
    }

    [Fact]
    public void TimerIsDoneForEachKindAndFormatsDays()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(TimerMath.IsDone(new StreamTimer { Kind = TimerKind.Countdown, DurationMs = 1, State = TimerRunState.Running, RunningSince = now.AddSeconds(-1) }, now));
        Assert.True(TimerMath.IsDone(new StreamTimer { Kind = TimerKind.CountdownTo, TargetTime = now.AddSeconds(-1) }, now));
        Assert.False(TimerMath.IsDone(new StreamTimer { Kind = TimerKind.Stopwatch }, now));
        Assert.False(TimerMath.IsDone(new StreamTimer { Kind = TimerKind.StreamUptime }, now));
        Assert.Equal("48:00:00", TimerMath.Format(TimeSpan.FromDays(2).Milliseconds + (long)TimeSpan.FromDays(2).TotalMilliseconds, false));
    }
}
