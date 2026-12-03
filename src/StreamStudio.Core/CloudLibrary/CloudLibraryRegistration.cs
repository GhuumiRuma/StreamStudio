using Microsoft.Extensions.DependencyInjection;

namespace StreamStudio.Core.CloudLibrary;

public static class CloudLibraryRegistration
{
    /// <summary>Registers the cloud library: sign-in, library calls, the notes about what was sent, and the sync. Nothing runs until asked.</summary>
    public static IServiceCollection AddStreamStudioCloudLibrary(this IServiceCollection services)
    {
        services.AddSingleton<ICloudAccountStore, CloudAccountStore>();
        services.AddSingleton<MsalCloudSignIn>();
        services.AddSingleton<ICloudTokenProvider>(sp => sp.GetRequiredService<MsalCloudSignIn>());
        services.AddSingleton<ICloudLibraryApi, ConfiguredCloudLibraryApi>();
        services.AddSingleton<IBlockTransport, AzureBlockTransport>();
        services.AddSingleton(sp => new CloudDownloader(sp.GetRequiredService<ICloudLibraryApi>(), CloudDownloader.CreateHttpClient()));
        services.AddSingleton<CloudUploader>();
        services.AddSingleton<CloudUploadEligibility>();
        services.AddSingleton<CloudSyncJournal>();
        services.AddSingleton<CloudSyncService>();
        return services;
    }
}
