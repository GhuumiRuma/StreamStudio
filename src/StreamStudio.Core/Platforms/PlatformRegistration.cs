using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Platforms.Kick;

namespace StreamStudio.Core.Platforms;

public static class PlatformRegistration
{
    /// <summary>
    /// Registers the Twitch and Kick channels as <see cref="IChannelPlatform"/> and their sign-ins. Needs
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
        services.TryAddSingleton<KickApi>();
        services.TryAddSingleton<KickAccount>();
        services.TryAddSingleton<IKickAccount>(static sp => sp.GetRequiredService<KickAccount>());
        services.TryAddSingleton<KickChannel>();
        services.AddSingleton<IChannelPlatform>(static sp => sp.GetRequiredService<KickChannel>());
        services.AddHostedService<PlatformsHostedService>();
        return services;
    }
}

/// <summary>Starts following connected channels and live state with Stream Studio, and stops with it.</summary>
internal sealed class PlatformsHostedService(TwitchAccount account, TwitchChannel channel, KickChannel kick) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        account.Start();
        channel.Start();
        kick.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        channel.Stop();
        kick.Dispose();
        account.Stop();
        return Task.CompletedTask;
    }
}
