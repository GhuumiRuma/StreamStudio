using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Security;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Storage;

public static class StorageRegistration
{
    /// <summary>Registers settings, studio, saved layouts, saved looks, secret store, media library and "My recordings" services.</summary>
    public static IServiceCollection AddStreamStudioStorage(this IServiceCollection services)
    {
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<SettingsService>());

        services.AddSingleton<StudioService>();
        services.AddSingleton<IStudioService>(sp => sp.GetRequiredService<StudioService>());
        services.AddSingleton<IStudioStateProvider>(sp => sp.GetRequiredService<StudioService>());
        services.AddSingleton<IHostedService>(sp => new StudioFlushHostedService(sp.GetRequiredService<StudioService>()));

        services.AddSingleton<ShallotService>();
        services.AddSingleton<IShallotService>(sp => sp.GetRequiredService<ShallotService>());
        services.AddSingleton<IHostedService>(sp => new ShallotFlushHostedService(sp.GetRequiredService<ShallotService>()));

        services.AddSingleton<LayoutLibrary>();
        services.AddSingleton<ILayoutLibrary>(sp => sp.GetRequiredService<LayoutLibrary>());

        services.AddSingleton<FaceLookLibrary>();
        services.AddSingleton<IFaceLookLibrary>(sp => sp.GetRequiredService<FaceLookLibrary>());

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

        // One shared "My recordings" for the whole app: the recorder saves into it and every Record area reads from it.
        services.AddSingleton<RecordingLibrary>();
        services.AddSingleton<IRecordingLibrary>(sp => sp.GetRequiredService<RecordingLibrary>());
        services.AddSingleton<SoundboardImporter>();
        services.AddSingleton<ISoundboardImporter>(sp => sp.GetRequiredService<SoundboardImporter>());

        return services;
    }
}

