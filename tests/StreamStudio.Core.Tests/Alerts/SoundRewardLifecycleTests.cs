using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Alerts;

public sealed class SoundRewardLifecycleTests
{
    [Fact]
    public async Task It_restores_on_each_listening_run_and_cancels_rewards_when_live_streaming_stops()
    {
        var alerts = new FakeAlerts();
        var rewards = new FakeRewards();
        var keys = new FakeKeys();
        var queue = new FakeQueue();
        var service = new SoundRewardLifecycle(alerts, rewards, keys, queue, NullLogger<SoundRewardLifecycle>.Instance);
        await service.StartAsync(CancellationToken.None);
        Assert.Equal(0, rewards.Restores);

        alerts.Set(AlertsListening.Connecting);
        await Task.Delay(50);
        Assert.Equal(0, rewards.Restores);
        alerts.Set(AlertsListening.Listening);
        await rewards.Restored.Task.WaitAsync(TimeSpan.FromSeconds(5));
        alerts.Set(AlertsListening.Reconnecting);
        Assert.Equal(1, rewards.Restores);

        keys.Set(new SoundKeysState(true, null, null));
        keys.Set(new SoundKeysState(false, DateTimeOffset.UtcNow.AddMinutes(1), null));
        Assert.Equal(1, queue.Cancellations);

        rewards.Restored = NewSignal();
        alerts.Set(AlertsListening.Listening);
        await rewards.Restored.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, rewards.Restores);

        await service.StopAsync(CancellationToken.None);
        Assert.Equal(2, queue.Cancellations);
        Assert.Equal(1, rewards.Pauses);
    }

    [Fact]
    public async Task Shutdown_cancels_and_awaits_restore_before_pausing_rewards()
    {
        var alerts = new FakeAlerts();
        var rewards = new FakeRewards { BlockRestore = true };
        var service = new SoundRewardLifecycle(alerts, rewards, new FakeKeys(), new FakeQueue(), NullLogger<SoundRewardLifecycle>.Instance);
        await service.StartAsync(CancellationToken.None);
        alerts.Set(AlertsListening.Listening);
        await rewards.RestoreStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await service.StopAsync(CancellationToken.None);

        Assert.Equal(["restore-start", "restore-end", "pause"], rewards.Events);
    }

    [Fact]
    public async Task Real_host_stops_services_in_reverse_registration_order()
    {
        var stopped = new List<string>();
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton<IHostedService>(new StopRecorder("platforms", stopped));
            services.AddSingleton<IHostedService>(new StopRecorder("alerts", stopped));
            services.AddSingleton<IHostedService>(new StopRecorder("sound rewards", stopped));
        }).Build();

        await host.StartAsync();
        await host.StopAsync();

        Assert.Equal(["sound rewards", "alerts", "platforms"], stopped);
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class FakeAlerts : ITwitchAlerts
    {
        public AlertsStatus Status { get; private set; } = AlertsStatus.Off;
        public event EventHandler? Changed;

        public void Set(AlertsListening listening)
        {
            Status = new AlertsStatus(listening, [], []);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeRewards : ITwitchSoundRewardLifecycle
    {
        public int Restores { get; private set; }
        public int Pauses { get; private set; }
        public bool BlockRestore { get; init; }
        public List<string> Events { get; } = [];
        public TaskCompletionSource Restored { get; set; } = NewSignal();
        public TaskCompletionSource RestoreStarted { get; } = NewSignal();

        public async Task RestoreManagedAsync(CancellationToken cancellationToken)
        {
            Restores++;
            Events.Add("restore-start");
            RestoreStarted.TrySetResult();
            Restored.TrySetResult();
            try
            {
                if (BlockRestore) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                Events.Add("restore-end");
            }
        }

        public Task PauseManagedAsync(CancellationToken cancellationToken)
        {
            Pauses++;
            Events.Add("pause");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeKeys : ISoundKeys
    {
        public SoundKeysState State { get; private set; } = SoundKeysState.Off;
        public event EventHandler? Changed;
        public void StartTest() { }
        public void StopTest() { }

        public void Set(SoundKeysState state)
        {
            State = state;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeQueue : IAlertQueue
    {
        public int Cancellations { get; private set; }
        public AlertQueueStatus Status => AlertQueueStatus.Idle;
        public IReadOnlyList<AlertHistoryItem> Recent => [];
        public event EventHandler? Changed { add { } remove { } }
        public AlertAddResult Add(AlertEvent alert) => AlertAddResult.Off;
        public AlertAddResult Test(AlertKind kind) => AlertAddResult.Off;
        public bool Replay(string historyId) => false;
        public void Skip() { }
        public void ClearWaiting() { }
        public void SetPaused(bool paused) { }
        public void CancelSoundRewards() => Cancellations++;
    }

    private sealed class StopRecorder(string name, List<string> stopped) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            stopped.Add(name);
            return Task.CompletedTask;
        }
    }
}
