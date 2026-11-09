using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Storage;

public static class StorageRegistration
{
    /// <summary>Registers settings, studio, saved layouts, secret store and media library services.</summary>
    public static IServiceCollection AddStreamStudioStorage(this IServiceCollection services)
    {
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<SettingsService>());

        services.AddSingleton<StudioService>();
        services.AddSingleton<IStudioService>(sp => sp.GetRequiredService<StudioService>());
        services.AddSingleton<IStudioStateProvider>(sp => sp.GetRequiredService<StudioService>());
        services.AddSingleton<IHostedService>(sp => new StudioFlushHostedService(sp.GetRequiredService<StudioService>()));

        services.AddSingleton<LayoutLibrary>();
        services.AddSingleton<ILayoutLibrary>(sp => sp.GetRequiredService<LayoutLibrary>());

        services.AddSingleton<SecretStore>();
        services.AddSingleton<ISecretStore>(sp => sp.GetRequiredService<SecretStore>());

        services.AddSingleton<MediaLibrary>();
        services.AddSingleton<IMediaLibrary>(sp => sp.GetRequiredService<MediaLibrary>());
        services.AddSingleton<IEmoteExporter>(sp => new EmoteExporter(
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<EmoteExporter>>()));
        services.AddSingleton<IHostedService>(sp => new MediaCleanupHostedService(
            sp.GetRequiredService<AppPaths>(),
            sp.GetRequiredService<IStudioService>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MediaCleanupHostedService>>()));

        return services;
    }
}

