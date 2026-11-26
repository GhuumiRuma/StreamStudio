using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Common;
using StreamStudio.Core.Platforms.Twitch.Chat;

namespace StreamStudio.Core.Chat;

public static class ChatRegistration
{
    /// <summary>
    /// Registers the merged <see cref="IChatFeed"/>, its chat sources (Twitch only, for now) and the hosted service that
    /// connects them while something shows chat. Add a platform by registering one more <see cref="IChatSource"/>.
    /// </summary>
    public static IServiceCollection AddStreamStudioChat(this IServiceCollection services)
    {
        services.AddSingleton<ChatFeedOptions>();
        services.AddSingleton(_ => TwitchChatOptions.ForEnvironment(Environment.GetEnvironmentVariable));
        services.AddSingleton<TwitchChatSource>();
        services.AddSingletonAs<TwitchChatSource, IChatSource>();
        services.AddSingleton<ChatFeed>();
        services.AddSingletonAs<ChatFeed, IChatFeed>();
        services.AddHostedService<ChatHostedService>();
        return services;
    }
}
