using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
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
        services.TryAddSingleton<ITwitchSoundRewards, TwitchSoundRewards>();
        services.TryAddSingleton(static _ => TwitchEventSubOptions.ForEnvironment(Environment.GetEnvironmentVariable));
        services.TryAddSingleton<TwitchEventSub>();
        services.TryAddSingleton<TwitchAlerts>();
        services.TryAddSingleton<ITwitchAlerts>(static sp => sp.GetRequiredService<TwitchAlerts>());
        services.AddHostedService<AlertsHostedService>();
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
