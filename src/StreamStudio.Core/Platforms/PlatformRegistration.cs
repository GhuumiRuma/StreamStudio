using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Platforms;

public static class PlatformRegistration
{
    /// <summary>
    /// Registers her channel on each platform Stream Studio can read and change (0.11.0: Twitch) as
    /// <see cref="IChannelPlatform"/>, and Twitch's sign-in as <see cref="ITwitchAccount"/>. Needs
    /// <see cref="Hotkeys.ISoundKeys"/> (for whether she's live), settings, secrets and masking.
    /// </summary>
    public static IServiceCollection AddStreamStudioPlatforms(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(static _ => TwitchApiOptions.ForEnvironment(Environment.GetEnvironmentVariable));
        services.TryAddSingleton(static sp => new TwitchApi(sp.GetRequiredService<TwitchApiOptions>(), sp.GetRequiredService<ILogger<TwitchApi>>()));
        services.TryAddSingleton(static sp => ActivatorUtilities.CreateInstance<TwitchAccount>(sp, TwitchClientId.BuiltIn));
        services.TryAddSingleton<ITwitchAccount>(static sp => sp.GetRequiredService<TwitchAccount>());
        services.TryAddSingleton<TwitchChannel>();
        services.AddSingleton<IChannelPlatform>(static sp => sp.GetRequiredService<TwitchChannel>());
        services.AddHostedService<PlatformsHostedService>();
        return services;
    }
}

/// <summary>Starts following her Twitch sign-in and live state with Stream Studio, and stops with it.</summary>
internal sealed class PlatformsHostedService(TwitchAccount account, TwitchChannel channel) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        account.Start();
        channel.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        channel.Stop();
        account.Stop();
        return Task.CompletedTask;
    }
}
