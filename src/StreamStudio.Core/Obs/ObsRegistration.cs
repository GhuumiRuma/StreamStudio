using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StreamStudio.Core.Layouts;

namespace StreamStudio.Core.Obs;

public static class ObsRegistration
{
    /// <summary>
    /// Registers <see cref="IObsController"/> and its auto-connect hosted service, plus the Studio services on the same
    /// connection: scenes and sources, layout undo and redo, live pictures, audio, OBS in the background, OBS's profile
    /// files and stream quality.
    /// </summary>
    public static IServiceCollection AddStreamStudioObs(this IServiceCollection services)
    {
        services.AddSingleton<ObsWebSocketOptions>();
        services.AddSingleton<ObsController>();
        services.AddSingleton<IObsController>(sp => sp.GetRequiredService<ObsController>());
        services.AddSingleton<IObsConnection>(sp => sp.GetRequiredService<ObsController>());
        services.AddHostedService<ObsAutoConnectService>();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAppVisibility, AlwaysVisible>();
        services.AddSingleton<IObsStudio, ObsStudioService>();
        services.AddSingleton<LayoutHistory>();
        services.AddSingleton<ILayoutHistory>(sp => sp.GetRequiredService<LayoutHistory>());
        services.AddSingleton<IObsPreview, ObsPreviewService>();
        services.AddSingleton<IObsAudio, ObsAudioService>();
        services.TryAddSingleton<IObsProcessHost, Win32ObsProcessHost>();
        services.TryAddSingleton<IProcessSnapshotProvider, Win32ProcessSnapshotProvider>();
        services.TryAddSingleton<IStreamingAppDetector, StreamingAppDetector>();
        services.TryAddSingleton<IObsOwnership, FileObsOwnership>();
        services.AddSingleton<IObsProcess, ObsProcessManager>();
        services.AddSingleton<IObsProfile, ObsProfileService>();
        services.AddSingleton<IObsQuality, ObsQualityService>();
        services.AddHostedService<ObsLaunchOnStartService>();
        return services;
    }
}

