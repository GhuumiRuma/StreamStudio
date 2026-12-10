using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.CloudLibrary;

public static class CloudLibraryRegistration
{
    /// <summary>Registers the cloud library: sign-in, library calls, the notes about what was sent, the sync and the file converter. Nothing runs until asked.</summary>
    public static IServiceCollection AddStreamStudioCloudLibrary(this IServiceCollection services)
    {
        services.AddSingleton<ICloudAccountStore, CloudAccountStore>();
        services.AddSingleton(_ => new CloudLibraryConnectionLookup());
        services.AddSingleton<MsalCloudSignIn>();
        services.AddSingletonAs<MsalCloudSignIn, ICloudTokenProvider, ICloudSignIn>();
        services.AddSingleton<ConfiguredCloudLibraryApi>();
        services.AddSingletonAs<ConfiguredCloudLibraryApi, ICloudLibraryApi, ICloudLibraryLister>();
        services.AddSingleton<IBlockTransport, AzureBlockTransport>();
        services.AddSingleton(sp => new CloudDownloader(sp.GetRequiredService<ICloudLibraryApi>(), CloudDownloader.CreateHttpClient()));
        services.AddSingleton<CloudUploader>();
        services.AddSingleton<ICloudFileConverter>(sp => new CloudFileConverter(
            sp.GetRequiredService<IToolLocator>(),
            sp.GetRequiredService<AppPaths>(),
            new ToolRunner(sp.GetService<HelperProcesses>()),
            sp.GetRequiredService<ISecretMasker>(),
            sp.GetRequiredService<ILogger<CloudFileConverter>>()));
        services.AddSingleton<CloudUploadEligibility>();
        services.AddSingleton<CloudSyncJournal>();
        services.AddSingleton<CloudSyncService>();
        services.AddSingletonAs<CloudSyncService, ICloudLibrarySync>();
        return services;
    }
}
