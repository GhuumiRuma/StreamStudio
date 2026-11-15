using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Alerts;

public static class AlertsRegistration
{
    /// <summary>
    /// Sound alerts for Twitch events (0.12.0): the alert queue (<see cref="IAlertQueue"/>), Twitch's EventSub connection,
    /// and what decides when it listens (<see cref="ITwitchAlerts"/>). Also tells Twitch's sign-in which permissions alerts
    /// need. Needs the overlay (<see cref="Studio.IStudioEvents"/>), the studio service, Twitch's sign-in
    /// (<see cref="Platforms.PlatformRegistration.AddStreamStudioPlatforms"/>), the sound keys and settings.
    /// </summary>
    public static IServiceCollection AddStreamStudioAlerts(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AlertQueue>();
        services.TryAddSingleton<IAlertQueue>(static sp => sp.GetRequiredService<AlertQueue>());
        services.TryAddSingleton<ITwitchScopeNeeds, AlertScopeNeeds>();
        services.TryAddSingleton<TwitchSoundRewards>();
        services.TryAddSingleton<ITwitchSoundRewards>(static sp => sp.GetRequiredService<TwitchSoundRewards>());
        services.TryAddSingleton<ITwitchSoundRewardLifecycle>(static sp => sp.GetRequiredService<TwitchSoundRewards>());
        services.TryAddSingleton(static _ => TwitchEventSubOptions.ForEnvironment(Environment.GetEnvironmentVariable));
        services.TryAddSingleton<TwitchEventSub>();
        services.TryAddSingleton<TwitchAlerts>();
        services.TryAddSingleton<ITwitchAlerts>(static sp => sp.GetRequiredService<TwitchAlerts>());
        services.AddHostedService<AlertsHostedService>();
        services.AddHostedService<SoundRewardLifecycle>();
        return services;
    }
}

/// <summary>Starts following her alerts with Stream Studio, and stops with it.</summary>
internal sealed class AlertsHostedService(TwitchAlerts alerts) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        alerts.Start();
        return Task.CompletedTask;
    }

    // Stream Studio gives its services a second to stop: closing a slow connection to Twitch carries on without it.
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await alerts.StopAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}

internal sealed class SoundRewardLifecycle(
    ITwitchAlerts alerts,
    ITwitchSoundRewardLifecycle rewards,
    ISoundKeys keys,
    IAlertQueue queue,
    ILogger<SoundRewardLifecycle> logger) : IHostedService
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private Task _activeRestore = Task.CompletedTask;
    private bool _listening;
    private bool _live;
    private bool _stopping;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _live = keys.State.Live;
        keys.Changed += OnKeysChanged;
        alerts.Changed += OnAlertsChanged;
        FollowListening();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        keys.Changed -= OnKeysChanged;
        alerts.Changed -= OnAlertsChanged;
        queue.CancelSoundRewards();
        Task activeRestore;
        lock (_gate)
        {
            _stopping = true;
            _listening = false;
            _lifetime.Cancel();
            activeRestore = _activeRestore;
        }
        await activeRestore.ConfigureAwait(false);
        try
        {
            await rewards.PauseManagedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Twitch sound rewards could not all be paused before the shutdown time limit.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Twitch sound rewards could not be paused while Stream Studio quit.");
        }
        _lifetime.Dispose();
    }

    private void OnKeysChanged(object? sender, EventArgs e)
    {
        var live = keys.State.Live;
        if (_live && !live) queue.CancelSoundRewards();
        _live = live;
    }

    private void OnAlertsChanged(object? sender, EventArgs e) => FollowListening();

    private void FollowListening()
    {
        var listening = alerts.Status.Listening == AlertsListening.Listening;
        lock (_gate)
        {
            if (_stopping) return;
            if (listening && !_listening && _activeRestore.IsCompleted)
                _activeRestore = RestoreAsync(_lifetime.Token);
            _listening = listening;
        }
    }

    private async Task RestoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await rewards.RestoreManagedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Twitch sound rewards could not be restored when alert listening resumed.");
        }
    }
}
