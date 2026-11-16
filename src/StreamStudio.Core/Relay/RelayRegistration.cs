using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Relay;

public static class RelayRegistration
{
    /// <summary>Registers <see cref="IRelayEngine"/> (also <see cref="IStreamRuntimeInfo"/>) and its hosted startup.</summary>
    public static IServiceCollection AddStreamStudioRelay(this IServiceCollection services)
    {
        services.TryAddSingleton<HelperProcesses>();
        services.TryAddSingleton<VerticalPictureLink>();
        services.TryAddSingleton<ISecureConnectionCheck, WindowsSecureConnectionCheck>();
        services.TryAddSingleton<ITrustedRootsFile, WindowsTrustedRootsFile>();
        services.AddSingleton<StreamRecording>();
        services.AddSingleton<IStreamRecording>(static sp => sp.GetRequiredService<StreamRecording>());
        services.AddSingleton<IOfflineRecording, OfflineRecording>();
        services.AddSingleton<ICommentaryEditPlanner, CommentaryEditPlanner>();
        services.AddSingleton<RelayEngine>();
        services.AddSingleton<IRelayEngine>(static sp => sp.GetRequiredService<RelayEngine>());
        services.AddSingleton<IStreamRuntimeInfo>(static sp => sp.GetRequiredService<RelayEngine>());
        services.AddHostedService(static sp => sp.GetRequiredService<RelayEngine>());
        return services;
    }
}
