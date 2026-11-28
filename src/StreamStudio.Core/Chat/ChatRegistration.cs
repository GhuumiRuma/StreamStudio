using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StreamStudio.Core.Platforms.Twitch.Chat;
using StreamStudio.Core.Platforms.Kick;
using StreamStudio.Core.Platforms.YouTube;

namespace StreamStudio.Core.Chat;

public static class ChatRegistration
{
    /// <summary>
    /// Registers the merged <see cref="IChatFeed"/>, its chat sources and the hosted service that
    /// connects them while something shows chat. Add a platform by registering one more <see cref="IChatSource"/>.
    /// </summary>
    public static IServiceCollection AddStreamStudioChat(this IServiceCollection services)
    {
        services.AddSingleton<ChatFeedOptions>();
        services.AddSingleton(_ => TwitchChatOptions.ForEnvironment(Environment.GetEnvironmentVariable));
        services.AddSingleton<TwitchChatSource>();
        services.AddSingleton<IChatSource>(sp => sp.GetRequiredService<TwitchChatSource>());
        services.AddSingleton<KickChatSettings>();
        services.AddSingleton<IKickChatSettings>(sp => sp.GetRequiredService<KickChatSettings>());
        services.AddSingleton<IKickChatTransport, KickChatTransport>();
        services.AddSingleton<KickChatSource>();
        services.AddSingleton<IChatSource>(sp => sp.GetRequiredService<KickChatSource>());
        services.TryAddSingleton<YouTubeApi>();
        services.TryAddSingleton<YouTubeAccount>();
        services.TryAddSingleton<IYouTubeAccount>(sp => sp.GetRequiredService<YouTubeAccount>());
        services.AddSingleton<YouTubeChatSource>();
        services.AddSingleton<IChatSource>(sp => sp.GetRequiredService<YouTubeChatSource>());
        services.AddSingleton<ChatFeed>();
        services.AddSingleton<IChatFeed>(sp => sp.GetRequiredService<ChatFeed>());
        services.AddHostedService<ChatHostedService>();
        return services;
    }
}
