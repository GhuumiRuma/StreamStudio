using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Platforms.Kick;
using StreamStudio.Core.Platforms.YouTube;

namespace StreamStudio.Core.Platforms;

public static class PlatformRegistration
{
    /// <summary>
    /// Registers the Twitch, YouTube and Kick channels (in Go Live order) as <see cref="IChannelPlatform"/> and their sign-ins. Needs
    /// <see cref="Hotkeys.ISoundKeys"/> (for whether she's live), settings, secrets and masking.
    /// </summary>
    public static IServiceCollection AddStreamStudioPlatforms(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(static _ => TwitchApiOptions.ForEnvironment(Environment.GetEnvironmentVariable));
        services.TryAddSingleton(static sp => new TwitchApi(sp.GetRequiredService<TwitchApiOptions>(), sp.GetRequiredService<ILogger<TwitchApi>>()));
        services.TryAddSingleton(static sp => ActivatorUtilities.CreateInstance<TwitchAccount>(sp, TwitchClientId.BuiltIn));
        services.TryAddSingletonAs<TwitchAccount, ITwitchAccount>();
        services.TryAddSingleton<TwitchChannel>();
        services.AddSingletonAs<TwitchChannel, IChannelPlatform>();
        services.TryAddSingleton<IStreamRecordingTitle, TwitchStreamRecordingTitle>();
        services.TryAddSingleton<KickApi>();
        services.TryAddSingleton<KickAccount>();
        services.TryAddSingleton<IKickAccount>(static sp => sp.GetRequiredService<KickAccount>());
        services.TryAddSingleton<YouTubeApi>();
        services.TryAddSingleton<YouTubeAccount>();
        services.TryAddSingleton<IYouTubeAccount>(static sp => sp.GetRequiredService<YouTubeAccount>());
        services.TryAddSingleton<YouTubeChannel>();
        services.AddSingleton<IChannelPlatform>(static sp => sp.GetRequiredService<YouTubeChannel>());
        services.TryAddSingleton<KickChannel>();
        services.AddSingleton<IChannelPlatform>(static sp => sp.GetRequiredService<KickChannel>());
        services.AddHostedService<PlatformsHostedService>();
        return services;
    }
}

/// <summary>Starts following connected channels and live state with Stream Studio, and stops with it.</summary>
internal sealed class PlatformsHostedService(TwitchAccount account, TwitchChannel channel, KickChannel kick, YouTubeChannel youtube) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        account.Start();
        channel.Start();
        kick.Start();
        youtube.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        channel.Stop();
        kick.Dispose();
        youtube.Dispose();
        account.Stop();
        return Task.CompletedTask;
    }
}
